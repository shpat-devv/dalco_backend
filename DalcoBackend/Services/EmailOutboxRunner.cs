using DalcoBackend.Data;
using DalcoBackend.Models;
using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Services;

/// <summary>
/// Sends the emails in the outbox: right after Wake, and every minute for retries and for emails left over
/// from before a restart. A failed email is retried after 1, 2, 4, ... minutes (about 17 hours in total).
/// </summary>
public class EmailOutboxRunner(IServiceScopeFactory scopes, ILogger<EmailOutboxRunner> logger) : BackgroundService
{
    public const int MaxAttempts = 11;
    private const int BatchSize = 50;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _wake = new(0);
    private readonly SemaphoreSlim _sending = new(1, 1);

    /// <summary>Call after committing new emails, so they don't wait for the next poll.</summary>
    public void Wake() => _wake.Release();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await _wake.WaitAsync(PollInterval, stoppingToken);
                while (_wake.Wait(0)) { } // One pass covers every wake-up so far.

                try
                {
                    await SendPendingAsync(stoppingToken);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // E.g. database unavailable. An escaping exception would stop the whole API.
                    logger.LogError(e, "Sending queued emails failed; retrying at the next poll.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>Tries every email that is due now once.</summary>
    public async Task SendPendingAsync(CancellationToken cancellationToken = default)
    {
        await _sending.WaitAsync(cancellationToken);
        try
        {
            List<OutboxEmail> batch;
            do
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

                var now = DateTime.UtcNow;
                batch = await db.OutboxEmails.AsNoTracking()
                    .Where(e => e.NextAttemptAt <= now)
                    .OrderBy(e => e.Id)
                    .Take(BatchSize)
                    .ToListAsync(cancellationToken);

                foreach (var email in batch)
                    await SendAsync(db, sender, email, cancellationToken);
            } while (batch.Count == BatchSize);
        }
        finally
        {
            _sending.Release();
        }
    }

    private async Task SendAsync(
        AppDbContext db, IEmailSender sender, OutboxEmail email, CancellationToken cancellationToken)
    {
        // Count the attempt and schedule the retry first: this claims the email if several API instances
        // run, and a crash while sending leads to a retry instead of a lost email.
        var attempt = email.Attempts + 1;
        var retryAt = DateTime.UtcNow.AddMinutes(Math.Pow(2, email.Attempts));
        var claimed = await db.OutboxEmails
            .Where(e => e.Id == email.Id && e.Attempts == email.Attempts)
            .ExecuteUpdateAsync(set => set
                .SetProperty(e => e.Attempts, attempt)
                .SetProperty(e => e.NextAttemptAt, retryAt), cancellationToken);
        if (claimed == 0)
            return;

        try
        {
            await sender.SendAsync(email, cancellationToken);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            if (attempt < MaxAttempts)
            {
                logger.LogWarning(e, "Sending email {Id} failed (attempt {Attempt}); next attempt at {RetryAt:u}.",
                    email.Id, attempt, retryAt);
                return;
            }
            logger.LogError(e, "Sending email {Id} failed {Attempt} times; giving up.", email.Id, attempt);
        }

        // Not cancellable: the email is out, so make sure it isn't sent again.
        await db.OutboxEmails.Where(e => e.Id == email.Id).ExecuteDeleteAsync(CancellationToken.None);
    }
}
