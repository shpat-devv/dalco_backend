namespace DalcoBackend.Services;

public static class Roles
{
    public const string User = "User";
    public const string Admin = "Admin";
}

public static class RateLimits
{
    /// <summary>Per-client-IP limit on login, register and refresh (brute force / credential stuffing).</summary>
    public const string Auth = "auth";

    /// <summary>Per-user limit on requests that call the AI provider, which cost money.</summary>
    public const string Ai = "ai";
}
