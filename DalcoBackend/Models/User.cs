using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Models;

// Username and Email are stored trimmed and lower-cased (see UserController), so the
// unique indexes are effectively case-insensitive on every database provider.
[Index(nameof(Username), IsUnique = true)]
[Index(nameof(Email), IsUnique = true)]
public class User
{
    public int Id { get; set; }
    [MaxLength(20)]
    public required string Username { get; set; }
    [MaxLength(50)]
    public required string Email { get; set; }
    [MaxLength(300)]
    public required string HashedPass { get; set; }
    [MaxLength(20)]
    public required string Role { get; set; }
    // Null until the user confirms the address through the emailed link (LinkController). UTC.
    public DateTime? EmailVerifiedAt { get; set; }
    // When the last verification email was requested, to limit how often one can be sent. UTC.
    public DateTime? VerificationSentAt { get; set; }
}
