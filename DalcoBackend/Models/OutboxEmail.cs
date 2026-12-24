using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Models;

/// <summary>
/// An email waiting to be sent. Saved in the same transaction as the change it is about, delivered by
/// EmailOutboxRunner and deleted once sent (the body can contain a private link). Times are UTC.
/// </summary>
public class OutboxEmail
{
    public int Id { get; set; }
    // Sent along with every attempt, so the provider drops duplicates when a retry follows a lost response.
    public Guid IdempotencyKey { get; set; } = Guid.NewGuid();
    [MaxLength(50)]
    public required string To { get; set; }
    [MaxLength(200)]
    public required string Subject { get; set; }
    public required string HtmlBody { get; set; }
    public required string TextBody { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
}
