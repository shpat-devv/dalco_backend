using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using DalcoDemo.Models;
using DalcoDemo.Dtos;
using DalcoDemo.Data;
using DalcoDemo.Services;
using Microsoft.AspNetCore.Authorization;

namespace DalcoDemo.Controllers;

[ApiController]
[Route("api/user")]
public class UserController(AppDbContext db, AuthService authService, IPasswordHasher<User> passwordHasher)
    : ControllerBase
{
    private const string InvalidCredentials = "Invalid credentials.";

    //When the user does not exist, so "unknown user" takes as long as "wrong password"
    private static readonly string DummyHash = new PasswordHasher<User>().HashPassword(null!, "dummy-password");

    [HttpPost("register")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<ActionResult<UserResponse>> Register(UserRegisterDto request)
    {
        var username = Normalize(request.Username);
        var email = Normalize(request.Email);

        if (await db.Users.AnyAsync(u => u.Username == username || u.Email == email))
            return Conflict("Username or email is already in use.");

        var user = new User { Username = username, Email = email, HashedPass = "", Role = Roles.User };
        user.HashedPass = passwordHasher.HashPassword(user, request.Password);
        db.Users.Add(user);

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Lost a race with a concurrent registration; the unique index caught it.
            if (await db.Users.AnyAsync(u => u.Username == username || u.Email == email))
                return Conflict("Username or email is already in use.");
            throw;
        }

        return CreatedAtAction(nameof(Me), UserResponse.From(user));
    }

    [HttpPost("login")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<ActionResult<Token>> Login(UserLoginDto request)
    {
        var identifier = Normalize(request.UsernameOrEmail);

        // Usernames cannot contain '@', so the identifier matches at most one column.
        var user = identifier.Contains('@')
            ? await db.Users.FirstOrDefaultAsync(u => u.Email == identifier)
            : await db.Users.FirstOrDefaultAsync(u => u.Username == identifier);

        var result = passwordHasher.VerifyHashedPassword(user!, user?.HashedPass ?? DummyHash, request.Password);
        if (user is null || result == PasswordVerificationResult.Failed)
            return Unauthorized(InvalidCredentials);

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.HashedPass = passwordHasher.HashPassword(user, request.Password);
            await db.SaveChangesAsync();
        }

        return Ok(await authService.IssueTokensAsync(user));
    }

    // Anonymous on purpose: the access token is usually already expired when the client refreshes.
    [HttpPost("refresh")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<ActionResult<Token>> Refresh(RefreshTokenDto request)
    {
        var token = await authService.RefreshAsync(request.RefreshToken);
        if (token is null)
            return Unauthorized("Invalid or expired refresh token.");

        return Ok(token);
    }

    // Revokes the given refresh token. The access token stays valid until it expires (minutes).
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(RefreshTokenDto request)
    {
        await authService.RevokeAsync(request.RefreshToken);
        return NoContent();
    }

    // Revokes every refresh token of the current user, signing them out on all devices.
    [Authorize]
    [HttpPost("logout-all")]
    public async Task<IActionResult> LogoutAll()
    {
        await authService.RevokeAllAsync(User.GetUserId());
        return NoContent();
    }

    [Authorize]
    [HttpGet]
    public async Task<ActionResult<UserResponse>> Me()
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == User.GetUserId());
        return Ok(UserResponse.From(user));
    }

    [Authorize]
    [HttpDelete]
    public async Task<IActionResult> DeleteCurrentUser()
    {
        // Owned projects (with their tasks and reports), task assignments, own reports and refresh
        // tokens are removed by the database (cascade delete); tasks they supervise keep existing with
        // SupervisorId set to null. Outstanding access tokens are rejected by OnTokenValidated (Program.cs).
        await db.Users.Where(u => u.Id == User.GetUserId()).ExecuteDeleteAsync();
        return NoContent();
    }
    private static string Normalize(string value) => value.Trim().ToLowerInvariant();
}
