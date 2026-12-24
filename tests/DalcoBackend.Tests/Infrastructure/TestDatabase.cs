using DalcoBackend.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DalcoBackend.Tests.Infrastructure;

/// <summary>
/// Temporary databases on a PostgreSQL server. DALCO_TEST_POSTGRES says which server and user (who must be allowed
/// to create databases); each caller gets its own database, created by migrating and dropped afterwards.
/// </summary>
public static class TestDatabase
{
    private static readonly string Server = Environment.GetEnvironmentVariable("DALCO_TEST_POSTGRES")
                                            ?? "Host=localhost;Username=postgres;Password=postgres";

    // A small pool per database: test classes run in parallel and a server allows 100 connections by default.
    public static string NewConnectionString() => new NpgsqlConnectionStringBuilder(Server)
    {
        Database = $"dalco_test_{Guid.NewGuid():N}", MaxPoolSize = 10
    }.ConnectionString;

    public static AppDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);

    public static async Task DropAsync(string connectionString)
    {
        await using var db = NewContext(connectionString);
        await db.Database.EnsureDeletedAsync();
    }
}
