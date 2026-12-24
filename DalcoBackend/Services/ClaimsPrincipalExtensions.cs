using System.Security.Claims;

namespace DalcoBackend.Services;

public static class ClaimsPrincipalExtensions
{
    /// <summary>
    /// The authenticated user's id. Only call on [Authorize] endpoints: JwtBearerEvents.OnTokenValidated
    /// (Program.cs) has already rejected tokens without a valid id or whose user no longer exists.
    /// </summary>
    public static int GetUserId(this ClaimsPrincipal user) =>
        int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? throw new InvalidOperationException("No user id claim; is the endpoint [Authorize]?"));
}
