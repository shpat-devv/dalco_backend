using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using DalcoBackend.Data;
using DalcoBackend.Dtos;
using DalcoBackend.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DalcoBackend.Services;

public class AuthService(AppDbContext db, IOptions<JwtOptions> options)
{
    private static readonly JwtSecurityTokenHandler TokenHandler = new();
    private readonly JwtOptions _options = options.Value;

    public async Task<Token> IssueTokensAsync(User user)
    {
        var now = DateTime.UtcNow;
        var (refreshToken, refreshEntity) = NewRefreshToken(user.Id, now);

        // Housekeeping: drop this user's refresh tokens that can never be used again.
        await db.RefreshTokens
            .Where(rt => rt.UserId == user.Id && rt.ExpiresAt <= now)
            .ExecuteDeleteAsync();

        db.RefreshTokens.Add(refreshEntity);
        await db.SaveChangesAsync();

        return BuildToken(user, now, refreshToken, refreshEntity.ExpiresAt);
    }

    /// <summary>
    /// Exchanges a refresh token for a new token pair. The presented token is revoked (rotation).
    /// Presenting an already-rotated token is treated as theft: every active token of that user is revoked.
    /// Returns null when the token is unknown, expired, revoked, or its user no longer exists.
    /// </summary>
    public async Task<Token?> RefreshAsync(string refreshToken)
    {
        var now = DateTime.UtcNow;
        var hash = Hash(refreshToken);

        var stored = await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(rt => rt.TokenHash == hash);
        if (stored is null)
            return null;

        if (stored.RevokedAt is not null)
        {
            if (stored.ReplacedByTokenHash is not null)
                await RevokeAllAsync(stored.UserId, now);
            return null;
        }

        if (stored.ExpiresAt <= now)
            return null;

        // Deleting a user cascades to their refresh tokens, but check anyway in case of a race.
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == stored.UserId);
        if (user is null)
            return null;

        var (newRefreshToken, newEntity) = NewRefreshToken(user.Id, now);

        await using var transaction = await db.Database.BeginTransactionAsync();

        // Conditional update so two concurrent refreshes with the same token cannot both succeed.
        var revoked = await db.RefreshTokens
            .Where(rt => rt.Id == stored.Id && rt.RevokedAt == null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(rt => rt.RevokedAt, now)
                .SetProperty(rt => rt.ReplacedByTokenHash, newEntity.TokenHash));
        if (revoked != 1)
            return null;

        db.RefreshTokens.Add(newEntity);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return BuildToken(user, now, newRefreshToken, newEntity.ExpiresAt);
    }

    /// <summary>Revokes one refresh token (logout). Unknown or already revoked tokens are ignored.</summary>
    public async Task RevokeAsync(string refreshToken)
    {
        var hash = Hash(refreshToken);
        await db.RefreshTokens
            .Where(rt => rt.TokenHash == hash && rt.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(rt => rt.RevokedAt, DateTime.UtcNow));
    }

    /// <summary>Revokes every active refresh token of a user (logout everywhere).</summary>
    public Task RevokeAllAsync(int userId) => RevokeAllAsync(userId, DateTime.UtcNow);

    private Task RevokeAllAsync(int userId, DateTime now) =>
        db.RefreshTokens
            .Where(rt => rt.UserId == userId && rt.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(rt => rt.RevokedAt, now));

    private Token BuildToken(User user, DateTime now, string refreshToken, DateTime refreshExpiresAt)
    {
        var accessExpiresAt = now.AddMinutes(_options.AccessTokenMinutes);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role)
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(_options.KeyBytes), SecurityAlgorithms.HmacSha512);

        var accessToken = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now,
            expires: accessExpiresAt,
            signingCredentials: credentials);

        return new Token
        {
            AccessToken = TokenHandler.WriteToken(accessToken),
            AccessTokenExpiresAt = accessExpiresAt,
            RefreshToken = refreshToken,
            RefreshTokenExpiresAt = refreshExpiresAt
        };
    }

    private (string Token, RefreshToken Entity) NewRefreshToken(int userId, DateTime now)
    {
        // 512 random bits; opaque to the client, not a JWT, so it can never be used as an access token.
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));
        var entity = new RefreshToken
        {
            UserId = userId,
            TokenHash = Hash(token),
            CreatedAt = now,
            ExpiresAt = now.AddDays(_options.RefreshTokenDays)
        };
        return (token, entity);
    }

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
}
