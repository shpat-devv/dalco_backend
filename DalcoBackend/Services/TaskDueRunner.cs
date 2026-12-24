using DalcoBackend.Data;
using DalcoBackend.Models;
using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Services;

/// <summary>
/// Polls (TaskNotifications:PollSeconds) for tasks whose NextUpdateDueAt has passed, notifies their workers (also by email)
/// and moves the due time on by UpdateFrequency days. The schedule is part of the task row, so it survives
/// restarts and disappears with the task.
/// </summary>
public class TaskDueRunner(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    EmailOutboxRunner outboxRunner,
    ILogger<TaskDueRunner> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(configuration.GetValue("TaskNotifications:PollSeconds", 60)));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunDueAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // E.g. database unavailable. An escaping exception would stop the whole API.
                    logger.LogError(e, "Checking for due tasks failed; retrying at the next poll.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>Notifies the workers of every task that is due now.</summary>
    public async Task RunDueAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var outbox = scope.ServiceProvider.GetRequiredService<EmailOutbox>();

        var now = DateTime.UtcNow;
        var due = await db.Tasks.AsNoTracking()
            .Where(t => t.NextUpdateDueAt <= now)
            .ToListAsync(cancellationToken);

        foreach (var task in due)
        {
            await NotifyWorkers(db, outbox, task, now, cancellationToken);
            outboxRunner.Wake();
        }
    }

    private static async Task NotifyWorkers(
        AppDbContext db, EmailOutbox outbox, ProjectTask task, DateTime now, CancellationToken cancellationToken)
    {
        // Stay on the original schedule. Periods missed while the API was down give one notification, not many.
        var dueAt = task.NextUpdateDueAt!.Value;
        var periods = (now - dueAt).Ticks / TimeSpan.FromDays(task.UpdateFrequency).Ticks + 1;
        var nextDueAt = dueAt.AddDays(periods * task.UpdateFrequency);

        // One transaction: the due time moves on if and only if the workers were notified.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Conditional update: skips tasks deleted, completed or rescheduled since the query, and lets only
        // one API instance handle each due time.
        var claimed = await db.Tasks
            .Where(t => t.Id == task.Id && t.NextUpdateDueAt == dueAt)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.NextUpdateDueAt, nextDueAt), cancellationToken);
        if (claimed == 0)
            return;

        var workers = await (
            from tu in db.TaskUsers
            join u in db.Users on tu.UserId equals u.Id
            where tu.TaskId == task.Id
            select new { AssignmentId = tu.Id, u.Username, u.Email }).ToListAsync(cancellationToken);
        foreach (var worker in workers)
        {
            db.TaskNotifications.Add(new TaskNotification { TaskUserId = worker.AssignmentId, DueAt = dueAt });
            outbox.AddReminder(task, dueAt, worker.Username, worker.Email);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
