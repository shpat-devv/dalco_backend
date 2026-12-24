using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using DalcoBackend.Models;
using DalcoBackend.Services;

namespace DalcoBackend.Tests.Infrastructure;

/// <summary>Records emails instead of sending them. Recipients in FailFor are refused.</summary>
public sealed class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<OutboxEmail> _sent = new();

    public ConcurrentDictionary<string, bool> FailFor { get; } = new();

    public Task SendAsync(OutboxEmail email, CancellationToken cancellationToken)
    {
        if (FailFor.ContainsKey(email.To))
            throw new HttpRequestException("Simulated email provider failure.");
        _sent.Enqueue(email);
        return Task.CompletedTask;
    }

    public OutboxEmail[] To(TestUser user, string subjectStart = "") => To(user.Email, subjectStart);

    public OutboxEmail[] To(string address, string subjectStart = "") =>
        _sent.Where(e => e.To == address && e.Subject.StartsWith(subjectStart)).ToArray();

    /// <summary>Path and query of the link in the email.</summary>
    public static string Link(OutboxEmail email) =>
        new Uri(Regex.Match(email.TextBody, @"http://\S+").Value).PathAndQuery;
}
