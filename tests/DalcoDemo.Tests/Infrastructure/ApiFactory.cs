using System.Security.Cryptography;
using DalcoDemo.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DalcoDemo.Tests.Infrastructure;

/// <summary>
/// Hosts the API in memory against its own temporary SQLite database (migrated on start, deleted on
/// dispose) with a random JWT key. Never touches DalcoDemo/dalco.db or DalcoDemo/.env.
/// Runs in the Production environment so error handling matches a deployed API.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"dalco-tests-{Guid.NewGuid():N}.db");

    public string JwtKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    /// <summary>Login/register/refresh attempts per minute. High by default so tests are never throttled.</summary>
    protected virtual int AuthPermitPerMinute => 100_000;

    public Api Api => new(CreateClient());

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // UseSetting (unlike ConfigureAppConfiguration) is visible while Program.cs reads configuration
        // before builder.Build(), which it does for the JWT key and the rate limit.
        builder.UseEnvironment("Production");
        builder.UseSetting("ConnectionStrings:DalcoDemoContext", $"Data Source={_dbPath}");
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("RateLimiting:AuthPermitPerMinute", AuthPermitPerMinute.ToString());
        // Keep test output readable: only warnings and errors (e.g. unhandled exceptions behind a 500).
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Warning");
        // Expected noise: SQLite table rebuilds in old migrations, no HTTPS port in the in-memory server.
        builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore.Migrations", "Error");
        builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore.HttpsPolicy", "Error");
    }

    public async ValueTask InitializeAsync()
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    /// <summary>Direct database access, for checks the API does not expose.</summary>
    public async Task<T> WithDb<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        GC.SuppressFinalize(this);
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-shm", "-wal" })
            File.Delete(_dbPath + suffix);
    }
}
