using System.ComponentModel.DataAnnotations;
using System.Text;

namespace DalcoBackend.Services;

/// <summary>Bound from the "Jwt" configuration section. Key comes from the environment (.env), never appsettings.</summary>
public class JwtOptions
{
    public const string SectionName = "Jwt";

    // HS512 needs a key of at least 512 bits.
    public const int MinKeyBytes = 64;

    [Required] public string Key { get; set; } = "";
    [Required] public string Issuer { get; set; } = "";
    [Required] public string Audience { get; set; } = "";
    [Range(1, 1440)] public int AccessTokenMinutes { get; set; } = 15;
    [Range(1, 365)] public int RefreshTokenDays { get; set; } = 7;

    public byte[] KeyBytes => Encoding.UTF8.GetBytes(Key);
}
