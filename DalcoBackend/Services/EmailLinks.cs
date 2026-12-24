using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace DalcoBackend.Services;

/// <summary>
/// Links in emails that work without logging in. The token is a JWT signed with the API's key; its audience
/// is the link's purpose, so it is not accepted as an access token or for another kind of link.
/// </summary>
public class EmailLinks(IOptions<JwtOptions> jwt, IOptions<EmailOptions> email)
{
    private const string VerifyEmail = "email-link:verify";
    private const string AcceptTask = "email-link:accept-task";

    public const int VerifyEmailDays = 3;
    public const int AcceptTaskDays = 30;

    private static readonly JsonWebTokenHandler Handler = new();

    public string VerifyEmailUrl(int userId) => Url("verify-email", VerifyEmail, userId, VerifyEmailDays);
    public string AcceptTaskUrl(int taskUserId) => Url("accept-task", AcceptTask, taskUserId, AcceptTaskDays);

    /// <summary>The user id, or null when the token is invalid or expired.</summary>
    public Task<int?> ReadVerifyEmailAsync(string? token) => ReadAsync(token, VerifyEmail);

    /// <summary>The assignment (TaskUser) id, or null when the token is invalid or expired.</summary>
    public Task<int?> ReadAcceptTaskAsync(string? token) => ReadAsync(token, AcceptTask);

    private string Url(string path, string purpose, int id, int days)
    {
        var token = Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Value.Issuer,
            Audience = purpose,
            Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = id.ToString() },
            Expires = DateTime.UtcNow.AddDays(days),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha512)
        });
        return $"{email.Value.PublicBaseUrl.TrimEnd('/')}/link/{path}?token={token}";
    }

    private async Task<int?> ReadAsync(string? token, string purpose)
    {
        if (string.IsNullOrEmpty(token))
            return null;

        var result = await Handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = jwt.Value.Issuer,
            ValidAudience = purpose,
            IssuerSigningKey = Key,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha512],
            ClockSkew = TimeSpan.Zero
        });
        return result.IsValid && int.TryParse(((JsonWebToken)result.SecurityToken).Subject, out var id) ? id : null;
    }

    private SymmetricSecurityKey Key => new(jwt.Value.KeyBytes);
}
