using DalcoBackend.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DalcoBackend.Tests;

/// <summary>Migrations must keep existing data: seed an old schema, migrate to the latest, check the values.</summary>
public sealed class MigrationTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"dalco-migration-{Guid.NewGuid():N}.db");
    private AppDbContext _db = null!;

    public ValueTask InitializeAsync()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_dbPath}").Options);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task All_migrations_apply_to_an_empty_database_and_match_the_model()
    {
        await _db.Database.MigrateAsync();

        Assert.Empty(await _db.Database.GetPendingMigrationsAsync());
        Assert.False(_db.Database.HasPendingModelChanges(), "The model has changes without a migration: run `dotnet ef migrations add`.");
    }

    [Fact]
    public async Task Old_data_survives_the_supervisor_rename_and_later_fix_ups()
    {
        var migrator = _db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261211100559_test1"); // last migration before Tasks.UserId -> SupervisorId
        await _db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Users (Id, Username, Email, HashedPass, Role) VALUES (1, 'Legacy', 'Legacy@Example.test', 'x', 'User');
            INSERT INTO Projects (Id, Name, Goal, Type, AIintegration, SupervisorVisable, WorkerVisable, UpdatedAt, UserId)
                VALUES (1, 'p', 'g', 't', 0, 1, 0, '2026-01-01', 1);
            INSERT INTO Tasks (Id, Name, Goal, UpdateFrequency, UpdatedAt, Progress, Completed, ProjectId, UserId)
                VALUES (1, 't', 'g', 1, '2026-01-01', 0, 0, 1, 1);
            """);

        await migrator.MigrateAsync(); // latest

        Assert.Equal(1, await Scalar<int>("SELECT SupervisorId AS Value FROM Tasks WHERE Id = 1"));
        Assert.Equal(1, await Scalar<int>("SELECT SupervisorVisible AS Value FROM Projects WHERE Id = 1"));
        Assert.Equal(0, await Scalar<int>("SELECT WorkerVisible AS Value FROM Projects WHERE Id = 1"));
        // Tasks that predate notifications get a due time, one period (here a day) after the migration.
        var due = await _db.Tasks.Where(t => t.Id == 1).Select(t => t.NextUpdateDueAt).SingleAsync();
        Assert.InRange(due!.Value, DateTime.UtcNow.AddHours(23), DateTime.UtcNow.AddHours(25));
        // Accounts that predate email verification can still log in.
        Assert.NotNull(await _db.Users.Where(u => u.Id == 1).Select(u => u.EmailVerifiedAt).SingleAsync());
        Assert.Equal("legacy", await Scalar<string>("SELECT Username AS Value FROM Users WHERE Id = 1"));
        Assert.Equal("legacy@example.test", await Scalar<string>("SELECT Email AS Value FROM Users WHERE Id = 1"));
    }

    private Task<T> Scalar<T>(string sql) => _db.Database.SqlQueryRaw<T>(sql).SingleAsync();

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-shm", "-wal" })
            File.Delete(_dbPath + suffix);
    }
}
