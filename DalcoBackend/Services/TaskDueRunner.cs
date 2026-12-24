using DalcoBackend.Data;
using DalcoBackend.Models;
using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Services;

/// <summary>
/// Polls (TaskNotifications:PollSeconds) for tasks whose NextUpdateDueAt has passed, notifies the workers who
/// haven't reported in that period (also by email) and moves the due time on by UpdateFrequency days. If nobody
/// reported, the supervisor is emailed, and from the second such period in a row also the project owner. The schedule is part of the task row, so it survives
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

    /// <summary>Handles every task that is due now.</summary>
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
            await HandleDue(db, outbox, task, now, cancellationToken);
            outboxRunner.Wake();
        }
    }

    private static async Task HandleDue(
        AppDbContext db, EmailOutbox outbox, ProjectTask task, DateTime now, CancellationToken cancellationToken)
    {
        // Stay on the original schedule. Periods missed while the API was down give one notification, not many.
        var dueAt = task.NextUpdateDueAt!.Value;
        var periods = (now - dueAt).Ticks / TimeSpan.FromDays(task.UpdateFrequency).Ticks + 1;
        var nextDueAt = dueAt.AddDays(periods * task.UpdateFrequency);

        var periodStart = dueAt.AddDays(-task.UpdateFrequency);

        // One transaction: the due time moves on if and only if the workers were notified.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Conditional update: skips tasks deleted, completed or rescheduled since the query, and lets only
        // one API instance handle each due time.
        var claimed = await db.Tasks
            .Where(t => t.Id == task.Id && t.NextUpdateDueAt == dueAt)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.NextUpdateDueAt, nextDueAt), cancellationToken);
        if (claimed == 0)
            return;

        // Read after the claim, which locks the task row: ReportController updates that row too, so a report
        // filed right now is either seen here or resets MissedUpdates afterwards.
        var reporters = await db.Reports
            .Where(r => r.TaskId == task.Id && r.CreatedAt >= periodStart)
            .Select(r => r.UserId).Distinct().ToListAsync(cancellationToken);
        var missedUpdates = reporters.Count > 0 ? 0 : task.MissedUpdates + 1;
        await db.Tasks.Where(t => t.Id == task.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.MissedUpdates, missedUpdates), cancellationToken);

        var workers = await (
            from tu in db.TaskUsers
            join u in db.Users on tu.UserId equals u.Id
            where tu.TaskId == task.Id
            select new { AssignmentId = tu.Id, UserId = u.Id, u.Username, u.Email }).ToListAsync(cancellationToken);
        foreach (var worker in workers.Where(w => !reporters.Contains(w.UserId)))
        {
            db.TaskNotifications.Add(new TaskNotification { TaskUserId = worker.AssignmentId, DueAt = dueAt });
            outbox.AddReminder(task, dueAt, worker.Username, worker.Email);
        }

        if (missedUpdates > 0)
        {
            // Workers who also supervise or own the task already got the reminder above.
            var ownerId = await db.Projects.Where(p => p.Id == task.ProjectId).Select(p => p.UserId)
                .SingleAsync(cancellationToken);
            var tellOwner = missedUpdates > 1 || task.SupervisorId is null;
            var workerIds = workers.Select(w => w.UserId).ToArray();
            var responsible = await db.Users.AsNoTracking()
                .Where(u => (u.Id == task.SupervisorId || (tellOwner && u.Id == ownerId)) && !workerIds.Contains(u.Id))
                .ToListAsync(cancellationToken);
            foreach (var user in responsible)
                outbox.AddMissedUpdate(task, missedUpdates, user.Username, user.Email);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
