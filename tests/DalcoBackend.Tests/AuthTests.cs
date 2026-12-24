using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace DalcoBackend.Tests;

public class AuthTests(ApiFactory factory) : ApiTestBase(factory)
{
    // ---------- register ----------

    [Fact]
    public async Task Register_returns_201_with_normalized_user_and_no_password()
    {
        var name = Api.UniqueName("Reg");
        var response = (await Api.Post("/api/user/register",
                new { username = name.ToUpperInvariant(), email = $" {name.ToUpperInvariant()}@Example.TEST ", password = TestUser.Password }))
            .Expect(HttpStatusCode.Created);

        Assert.Equal(name.ToLowerInvariant(), response.Body.GetProperty("username").GetString());
        Assert.Equal($"{name.ToLowerInvariant()}@example.test", response.Body.GetProperty("email").GetString());
        Assert.Equal("User", response.Body.GetProperty("role").GetString());
        Assert.False(response.Body.TryGetProperty("hashedPass", out _));
        Assert.EndsWith("/api/user", response.Location?.ToString());
    }

    [Fact]
    public async Task Register_rejects_duplicate_username_or_email_case_insensitively()
    {
        var user = await Api.NewUser();

        (await Api.Post("/api/user/register",
                new { username = user.Username.ToUpperInvariant(), email = "other-" + user.Email, password = TestUser.Password }))
            .Expect(HttpStatusCode.Conflict);
        (await Api.Post("/api/user/register",
                new { username = Api.UniqueName(), email = user.Email.ToUpperInvariant(), password = TestUser.Password }))
            .Expect(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("", "a@example.test", "Password-123")]           // missing username
    [InlineData("ab", "a@example.test", "Password-123")]         // username too short
    [InlineData("abcdefghijklmnopqrstu", "a@example.test", "Password-123")] // 21 characters
    [InlineData("has space", "a@example.test", "Password-123")]  // invalid character
    [InlineData("a@b", "a@example.test", "Password-123")]        // '@' would clash with email login
    [InlineData(" spaced ", "a@example.test", "Password-123")]   // validated before trimming
    [InlineData("validname", "not-an-email", "Password-123")]
    [InlineData("validname", "a@example.test", "short")]         // password under 8 characters
    public async Task Register_rejects_invalid_input_with_problem_details(string username, string email, string password)
    {
        var response = (await Api.Post("/api/user/register", new { username, email, password }))
            .Expect(HttpStatusCode.BadRequest);
        Assert.Equal("application/problem+json", response.ContentType);
    }

    // ---------- login ----------

    [Fact]
    public async Task Login_works_with_username_or_email_in_any_case()
    {
        var user = await Api.NewUser();

        foreach (var identifier in new[] { user.Username, user.Email, $"  {user.Email.ToUpperInvariant()} " })
        {
            var token = await Api.Login(identifier);
            Assert.False(string.IsNullOrEmpty(token.Body.GetProperty("accessToken").GetString()));
            Assert.False(string.IsNullOrEmpty(token.Body.GetProperty("refreshToken").GetString()));
            Assert.True(token.Body.GetProperty("accessTokenExpiresAt").GetDateTime() > DateTime.UtcNow);
        }
    }

    [Fact]
    public async Task Login_with_wrong_password_or_unknown_user_returns_401()
    {
        var user = await Api.NewUser();

        (await Api.Post("/api/user/login", new { usernameOrEmail = user.Username, password = "Wrong-Password-1" }))
            .Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/login", new { usernameOrEmail = Api.UniqueName("nobody"), password = TestUser.Password }))
            .Expect(HttpStatusCode.Unauthorized);
    }

    // ---------- access tokens ----------

    [Fact]
    public async Task Me_returns_the_current_user()
    {
        var user = await Api.NewUser();

        var me = (await Api.Get("/api/user", user.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.Equal(user.Id, me.Id);
        Assert.Equal(user.Username, me.Body.GetProperty("username").GetString());
    }

    [Fact]
    public async Task Protected_endpoints_need_a_valid_access_token()
    {
        var user = await Api.NewUser();

        (await Api.Get("/api/user")).Expect(HttpStatusCode.Unauthorized);
        (await Api.Get("/api/user", "not-a-jwt")).Expect(HttpStatusCode.Unauthorized);
        // A refresh token is opaque, not a JWT.
        (await Api.Get("/api/user", user.RefreshToken)).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Tokens_with_wrong_key_expired_or_for_unknown_users_are_rejected()
    {
        var user = await Api.NewUser();
        var otherKey = Convert.ToBase64String(new byte[64]);

        (await Api.Get("/api/user", Jwt(Factory.JwtKey, user.Id))).Expect(HttpStatusCode.OK); // sanity check
        (await Api.Get("/api/user", Jwt(otherKey, user.Id))).Expect(HttpStatusCode.Unauthorized);
        (await Api.Get("/api/user", Jwt(Factory.JwtKey, user.Id, expires: DateTime.UtcNow.AddSeconds(-1))))
            .Expect(HttpStatusCode.Unauthorized);
        (await Api.Get("/api/user", Jwt(Factory.JwtKey, int.MaxValue))).Expect(HttpStatusCode.Unauthorized);
    }

    // ---------- refresh tokens ----------

    [Fact]
    public async Task Refresh_rotates_tokens_and_reuse_revokes_the_whole_family()
    {
        var user = await Api.NewUser();

        var refreshed = (await Api.Post("/api/user/refresh", new { refreshToken = user.RefreshToken }))
            .Expect(HttpStatusCode.OK);
        var newAccess = refreshed.Body.GetProperty("accessToken").GetString()!;
        var newRefresh = refreshed.Body.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(user.RefreshToken, newRefresh);
        (await Api.Get("/api/user", newAccess)).Expect(HttpStatusCode.OK);

        // Reusing the rotated token looks like theft: 401 and every refresh token of the user is revoked.
        (await Api.Post("/api/user/refresh", new { refreshToken = user.RefreshToken })).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/refresh", new { refreshToken = newRefresh })).Expect(HttpStatusCode.Unauthorized);

        // Access tokens stay valid until they expire.
        (await Api.Get("/api/user", newAccess)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refresh_with_unknown_token_returns_401()
    {
        (await Api.Post("/api/user/refresh", new { refreshToken = "unknown" })).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/refresh", new { refreshToken = "" })).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Logout_revokes_only_the_given_refresh_token()
    {
        var user = await Api.NewUser();
        var secondSession = (await Api.Login(user.Username)).Body.GetProperty("refreshToken").GetString()!;

        (await Api.Post("/api/user/logout", new { refreshToken = user.RefreshToken })).Expect(HttpStatusCode.NoContent);

        (await Api.Post("/api/user/refresh", new { refreshToken = user.RefreshToken })).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/refresh", new { refreshToken = secondSession })).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_all_revokes_every_refresh_token_of_the_user()
    {
        var user = await Api.NewUser();
        var secondSession = (await Api.Login(user.Username)).Body.GetProperty("refreshToken").GetString()!;

        (await Api.Post("/api/user/logout-all", null)).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/logout-all", null, user.AccessToken)).Expect(HttpStatusCode.NoContent);

        (await Api.Post("/api/user/refresh", new { refreshToken = user.RefreshToken })).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/refresh", new { refreshToken = secondSession })).Expect(HttpStatusCode.Unauthorized);
    }

    // ---------- delete account ----------

    [Fact]
    public async Task Deleted_user_loses_access_immediately()
    {
        var user = await Api.NewUser();

        (await Api.Delete("/api/user", user.AccessToken)).Expect(HttpStatusCode.NoContent);

        (await Api.Get("/api/user", user.AccessToken)).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/refresh", new { refreshToken = user.RefreshToken })).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post("/api/user/login", new { usernameOrEmail = user.Username, password = TestUser.Password }))
            .Expect(HttpStatusCode.Unauthorized);

        // The name is free again.
        (await Api.Post("/api/user/register", new { username = user.Username, email = user.Email, password = TestUser.Password }))
            .Expect(HttpStatusCode.Created);
    }

    private static string Jwt(string key, int userId, DateTime? expires = null)
    {
        var expiresAt = expires ?? DateTime.UtcNow.AddMinutes(5);
        var token = new JwtSecurityToken(
            issuer: "DalcoBackend",
            audience: "DalcoBackend",
            claims: [new Claim(ClaimTypes.NameIdentifier, userId.ToString()), new Claim(ClaimTypes.Role, "User")],
            notBefore: expiresAt.AddMinutes(-10),
            expires: expiresAt,
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha512));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

/// <summary>Uses its own API instance with a limit of 3 so the throttling doesn't affect other tests.</summary>
public class RateLimitTests(RateLimitTests.LowLimitFactory factory) : IClassFixture<RateLimitTests.LowLimitFactory>
{
    public class LowLimitFactory : ApiFactory
    {
        protected override int AuthPermitPerMinute => 3;
    }

    [Fact]
    public async Task Login_is_rate_limited()
    {
        var api = factory.Api;
        var body = new { usernameOrEmail = "nobody", password = "Wrong-Password-1" };

        for (var i = 0; i < 3; i++)
            (await api.Post("/api/user/login", body)).Expect(HttpStatusCode.Unauthorized);
        (await api.Post("/api/user/login", body)).Expect(HttpStatusCode.TooManyRequests);
        (await api.Post("/api/user/register", new { username = "someone", email = "someone@example.test", password = "Password-123" }))
            .Expect(HttpStatusCode.TooManyRequests);
    }
}
