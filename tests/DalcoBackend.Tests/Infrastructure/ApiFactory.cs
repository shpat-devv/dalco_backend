using System.Security.Cryptography;
using DalcoBackend.Data;
using DalcoBackend.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DalcoBackend.Tests.Infrastructure;

/// <summary>
/// Hosts the API in memory against its own temporary SQLite database (migrated on start, deleted on
/// dispose) with a random JWT key. Never touches DalcoBackend/dalco.db or DalcoBackend/.env.
/// Runs in the Production environment so error handling matches a deployed API.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"dalco-tests-{Guid.NewGuid():N}.db");

    public string JwtKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    /// <summary>Login/register/refresh attempts per minute. High by default so tests are never throttled.</summary>
    protected virtual int AuthPermitPerMinute => 100_000;

    /// <summary>How often due tasks are checked. By default never during a test run; call TaskDueRunner.RunDueAsync.</summary>
    protected virtual int TaskPollSeconds => 86_400;

    /// <summary>Off by default, so test users can log in right after registering.</summary>
    protected virtual bool RequireVerifiedEmail => false;

    /// <summary>Receives all emails; nothing is ever sent for real.</summary>
    public FakeEmailSender Emails { get; } = new();

    /// <summary>Stands in for Claude; the real API is never called.</summary>
    public FakeProjectAi Ai { get; } = new();

    /// <summary>AI requests per user per hour.</summary>
    protected virtual int AiPermitPerHour => 100_000;

    public Api Api => new(CreateClient());

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // UseSetting (unlike ConfigureAppConfiguration) is visible while Program.cs reads configuration
        // before builder.Build(), which it does for the JWT key and the rate limit.
        builder.UseEnvironment("Production");
        builder.UseSetting("ConnectionStrings:DalcoBackendContext", $"Data Source={_dbPath}");
        builder.UseSetting("Jwt:Key", JwtKey);
        builder.UseSetting("RateLimiting:AuthPermitPerMinute", AuthPermitPerMinute.ToString());
        builder.UseSetting("TaskNotifications:PollSeconds", TaskPollSeconds.ToString());
        builder.UseSetting("RESEND_API_KEY", "re_test");
        builder.UseSetting("Email:PublicBaseUrl", "http://localhost");
        builder.UseSetting("Email:RequireVerified", RequireVerifiedEmail.ToString());
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IEmailSender>(Emails);
            services.AddSingleton<IProjectAi>(Ai);
        });
        builder.UseSetting("RateLimiting:AiPermitPerHour", AiPermitPerHour.ToString());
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
