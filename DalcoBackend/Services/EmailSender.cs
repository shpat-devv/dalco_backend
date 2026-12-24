using DalcoBackend.Models;
using Microsoft.Extensions.Options;
using Resend;

namespace DalcoBackend.Services;

/// <summary>Delivers one email. Throws when it was not accepted; EmailOutboxRunner then retries later.</summary>
public interface IEmailSender
{
    Task SendAsync(OutboxEmail email, CancellationToken cancellationToken);
}

public class ResendEmailSender(IResend resend, IOptions<EmailOptions> options, ILogger<ResendEmailSender> logger)
    : IEmailSender
{
    // Resend allows only a few requests per second; the outbox sends one at a time, so a pause is enough.
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(550);

    // Reserved names (RFC 2606) that can never receive mail, used by the .http files. Sending to them
    // would only produce bounces, which hurt the sender's reputation.
    private static readonly string[] ReservedDomains =
        ["test", "example", "invalid", "localhost", "example.com", "example.net", "example.org"];

    public async Task SendAsync(OutboxEmail email, CancellationToken cancellationToken)
    {
        if (IsReserved(email.To))
        {
            logger.LogInformation("Email {Id} not sent: the recipient's domain is reserved for testing.", email.Id);
            return;
        }

        var message = new EmailMessage
        {
            From = options.Value.From,
            Subject = email.Subject,
            HtmlBody = email.HtmlBody,
            TextBody = email.TextBody
        };
        message.To.Add(email.To);

        await resend.EmailSendAsync(email.IdempotencyKey.ToString(), message, cancellationToken);
        await Task.Delay(Pause, CancellationToken.None);
    }

    private static bool IsReserved(string address)
    {
        var domain = address[(address.LastIndexOf('@') + 1)..];
        return ReservedDomains.Any(d => domain == d || domain.EndsWith("." + d));
    }
}

/// <summary>Development without an API key: writes emails, including their links, to the log.</summary>
public class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(OutboxEmail email, CancellationToken cancellationToken)
    {
        logger.LogInformation("Email to {To}: {Subject}\n{Body}", email.To, email.Subject, email.TextBody);
        return Task.CompletedTask;
    }
}
