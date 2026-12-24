using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Models;

/// <summary>
/// A server-side refresh token. Only the SHA-256 hash of the token is stored, so a leaked
/// database does not hand out usable tokens. Tokens are single use: refreshing revokes the
/// old one and records its replacement.
/// </summary>
public class RefreshToken
{
    public int Id { get; set; }
    public required int UserId { get; set; }
    [MaxLength(64)]
    public required string TokenHash { get; set; }
    public required DateTime CreatedAt { get; set; }
    public required DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    [MaxLength(64)]
    public string? ReplacedByTokenHash { get; set; }

    public bool IsActive(DateTime now) => RevokedAt is null && ExpiresAt > now;
}
