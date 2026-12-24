using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Tests;

public sealed class MigrationTests : IAsyncLifetime
{
    private readonly string _connectionString = TestDatabase.NewConnectionString();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task All_migrations_apply_to_an_empty_database_and_match_the_model()
    {
        await using var db = TestDatabase.NewContext(_connectionString);
        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges(), "The model has changes without a migration: run `dotnet ef migrations add`.");
    }

    public async ValueTask DisposeAsync() => await TestDatabase.DropAsync(_connectionString);
}
