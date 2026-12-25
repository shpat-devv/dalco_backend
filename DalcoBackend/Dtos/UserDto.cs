using System.ComponentModel.DataAnnotations;
using DalcoBackend.Models;

namespace DalcoBackend.Dtos;

public class UserRegisterDto
{
    [Required]
    [StringLength(20, MinimumLength = 3)]
    [RegularExpression("^[A-Za-z0-9_.-]+$", ErrorMessage = "Username may only contain letters, digits, '_', '.' and '-'.")]
    public required string Username { get; set; }

    // [EmailAddress] alone also accepts "Name <a@b.c>" and "a@b.c,d", which mail providers read as other recipients.
    [Required]
    [MaxLength(50)]
    [EmailAddress]
    [RegularExpression(@"^\s*[^\s@<>()\[\],;:""\\]+@[^\s@<>()\[\],;:""\\]+\s*$", ErrorMessage = "Enter a plain email address.")]
    public required string Email { get; set; }

    [Required]
    [StringLength(128, MinimumLength = 8)]
    public required string Password { get; set; }
}

public class UserLoginDto
{
    [Required]
    [MaxLength(50)]
    public required string UsernameOrEmail { get; set; }

    [Required]
    [MaxLength(128)]
    public required string Password { get; set; }
}

public class ResendVerificationDto
{
    [Required]
    [MaxLength(50)]
    [EmailAddress]
    public required string Email { get; set; }
}

public class RefreshTokenDto
{
    [Required]
    [MaxLength(200)]
    public required string RefreshToken { get; set; }
}

public record UserResponse(int Id, string Username, string Email, string Role, bool EmailVerified)
{
    public static UserResponse From(User user) => new(user.Id, user.Username, user.Email, user.Role, user.EmailVerifiedAt is not null);
}
