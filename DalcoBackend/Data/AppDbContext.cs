using System.Text.Json;
using DalcoBackend.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DalcoBackend.Data;

public class AppDbContext (DbContextOptions<AppDbContext> options) : DbContext (options)
{
    public DbSet<User> Users { get; set; }
    public DbSet<Project> Projects { get; set; }
    public DbSet<ProjectTask> Tasks { get; set; }
    public DbSet<TaskUser> TaskUsers { get; set; }
    public DbSet<Report> Reports { get; set; }
    public DbSet<RefreshToken> RefreshTokens { get; set; }
    public DbSet<TaskNotification> TaskNotifications { get; set; }
    public DbSet<OutboxEmail> OutboxEmails { get; set; }
    public DbSet<TaskAnalysis> TaskAnalyses { get; set; }

    // All times are UTC, but SQLite doesn't store that. Without it, JSON times lack the "Z" and JavaScript
    // clients read them as local time.
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();

    private class UtcConverter() : ValueConverter<DateTime, DateTime>(
        time => time, time => DateTime.SpecifyKind(time, DateTimeKind.Utc));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Relationships are declared without navigation properties so the entities
        // keep serializing as flat rows. The database enforces them and deletes
        // dependent rows itself (EF Core turns on SQLite foreign keys per connection).

        modelBuilder.Entity<Project>()
            .HasOne<User>().WithMany()
            .HasForeignKey(project => project.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ProjectTask>(task =>
        {
            task.HasOne<Project>().WithMany()
                .HasForeignKey(t => t.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            // Deleting a supervisor must not delete tasks in someone else's project.
            task.HasOne<User>().WithMany()
                .HasForeignKey(t => t.SupervisorId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TaskUser>(taskUser =>
        {
            // A worker is assigned to a task at most once.
            taskUser.HasIndex(tu => new { tu.TaskId, tu.UserId }).IsUnique();

            taskUser.HasOne<ProjectTask>().WithMany()
                .HasForeignKey(tu => tu.TaskId)
                .OnDelete(DeleteBehavior.Cascade);

            taskUser.HasOne<User>().WithMany()
                .HasForeignKey(tu => tu.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectTask>().HasIndex(t => t.NextUpdateDueAt);
        modelBuilder.Entity<OutboxEmail>().HasIndex(e => e.NextAttemptAt);

        modelBuilder.Entity<TaskNotification>()
            .HasOne<TaskUser>().WithMany()
            .HasForeignKey(notification => notification.TaskUserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<TaskAnalysis>(analysis =>
        {
            analysis.HasOne<ProjectTask>().WithMany()
                .HasForeignKey(a => a.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            analysis.HasOne<User>().WithMany()
                .HasForeignKey(a => a.RequestedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
            analysis.HasOne<User>().WithMany()
                .HasForeignKey(a => a.ReviewedByUserId)
                .OnDelete(DeleteBehavior.SetNull);

            analysis.Property(a => a.Status).HasConversion<string>().HasMaxLength(30);
            analysis.Property(a => a.Blockers).HasConversion(
                blockers => JsonSerializer.Serialize(blockers, JsonSerializerOptions.Default),
                json => JsonSerializer.Deserialize<List<Blocker>>(json, JsonSerializerOptions.Default)!,
                // Written once and never edited, so comparing references is enough.
                new ValueComparer<List<Blocker>>((a, b) => ReferenceEquals(a, b), b => b.Count, b => b));
        });

        modelBuilder.Entity<Report>(report =>
        {
            report.HasOne<ProjectTask>().WithMany()
                .HasForeignKey(r => r.TaskId)
                .OnDelete(DeleteBehavior.Cascade);

            report.HasOne<Project>().WithMany()
                .HasForeignKey(r => r.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            report.HasOne<User>().WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RefreshToken>(refreshToken =>
        {
            refreshToken.HasIndex(rt => rt.TokenHash).IsUnique();

            refreshToken.HasOne<User>().WithMany()
                .HasForeignKey(rt => rt.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
