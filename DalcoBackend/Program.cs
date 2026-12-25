using System.Security.Claims;
using Anthropic;
using System.Threading.RateLimiting;
using DalcoBackend.Data;
using DalcoBackend.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Scalar.AspNetCore;
using Resend;

using DalcoBackend.Services;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

DotEnv.Load();

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpLogging(o => {});
builder.Services.AddControllers(options =>
{
    options.Filters.Add<DbConflictFilter>();
    options.Filters.Add<AiExceptionFilter>();
});

var connectionString = builder.Configuration.GetConnectionString("DalcoBackendContext");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException(
        "ConnectionStrings__DalcoBackendContext is missing. Set the PostgreSQL connection string in the " +
        "environment or in DalcoBackend/.env (see .env.example).");
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

//Gets key from config
var jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (jwt.KeyBytes.Length < JwtOptions.MinKeyBytes)
    throw new InvalidOperationException(
        $"Jwt__Key is missing or shorter than {JwtOptions.MinKeyBytes} bytes. " +
        "Copy .env.example to DalcoBackend/.env and set a random key (e.g. `openssl rand -base64 64`).");

builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddAuthentication(
        JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,

            ValidateAudience = true,
            ValidAudience = jwt.Audience,

            ValidateLifetime = true,
            RequireExpirationTime = true,

            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(jwt.KeyBytes),

            ValidAlgorithms = new[]
            {
                SecurityAlgorithms.HmacSha512
            },

            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role,

            ClockSkew = TimeSpan.Zero
        };

        options.Events = new JwtBearerEvents
        {
            // A signature check alone accepts tokens of deleted users until they expire.
            // Look the user up on every request, reject unknown users and take the role from the
            // database so role changes apply immediately instead of at the next login.
            OnTokenValidated = async context =>
            {
                var principal = context.Principal!;
                if (!int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                {
                    context.Fail("Token has no valid user id.");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var user = await db.Users.AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => new { u.Username, u.Role })
                    .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

                if (user is null)
                {
                    context.Fail("User no longer exists.");
                    return;
                }

                var identity = (ClaimsIdentity)principal.Identity!;
                foreach (var stale in identity.FindAll(c => c.Type is ClaimTypes.Role or ClaimTypes.Name).ToList())
                    identity.RemoveClaim(stale);
                identity.AddClaim(new Claim(ClaimTypes.Name, user.Username));
                identity.AddClaim(new Claim(ClaimTypes.Role, user.Role));
            }
        };
    });

builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();

// Notifies workers when a task's update period is over. Also a singleton so tests can trigger a check.
builder.Services.AddSingleton<TaskDueRunner>();
builder.Services.AddHostedService(services => services.GetRequiredService<TaskDueRunner>());

// Email: controllers and TaskDueRunner queue emails in the database, EmailOutboxRunner sends them with Resend.
builder.Services.AddOptions<EmailOptions>()
    .Bind(builder.Configuration.GetSection(EmailOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
var resendApiKey = builder.Configuration[EmailOptions.ApiKeyName];
if (!string.IsNullOrWhiteSpace(resendApiKey))
{
    builder.Services.AddResend(options =>
    {
        options.ApiToken = resendApiKey;
        options.ThrowExceptions = true; // EmailOutboxRunner relies on this to retry.
    }).ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30));
    builder.Services.AddScoped<IEmailSender, ResendEmailSender>();
}
else if (builder.Environment.IsDevelopment())
    builder.Services.AddScoped<IEmailSender, LogEmailSender>();
else
    throw new InvalidOperationException(
        $"{EmailOptions.ApiKeyName} is missing. Set it in the environment or in DalcoBackend/.env.");

builder.Services.AddSingleton<EmailLinks>();
builder.Services.AddScoped<EmailOutbox>();
builder.Services.AddSingleton<EmailOutboxRunner>();
builder.Services.AddHostedService(services => services.GetRequiredService<EmailOutboxRunner>());

// AI: the client finds ANTHROPIC_API_KEY or the `ant auth login` sign-in by itself, on first use.
builder.Services.AddOptions<AiOptions>()
    .Bind(builder.Configuration.GetSection(AiOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton(_ => new AnthropicClient { MaxRetries = 1 });
builder.Services.AddSingleton<IProjectAi, ClaudeProjectAi>();

// Login/register/refresh: a fixed number of attempts per client IP per minute, then 429.
// Behind a reverse proxy / load balancer, configure ForwardedHeaders so the real client IP is used.
var authPermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitPerMinute", 10);
var aiPermitLimit = builder.Configuration.GetValue("RateLimiting:AiPermitPerHour", 10);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(RateLimits.Auth, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermitLimit,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy(RateLimits.Ai, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.User.GetUserId(),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = aiPermitLimit,
                Window = TimeSpan.FromHours(1)
            }));
});

// The website runs on another origin, so browsers only let it call the API when CORS allows it. Tokens are sent
// in the Authorization header, not in cookies, so credentials are not allowed.
builder.Services.AddOptions<FrontendOptions>()
    .Bind(builder.Configuration.GetSection(FrontendOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddCors();
builder.Services.AddOptions<CorsOptions>().Configure<IOptions<FrontendOptions>>((cors, frontend) =>
    cors.AddDefaultPolicy(policy =>
    {
        if (frontend.Value.Origin is { } origin)
            policy.WithOrigins(origin).AllowAnyHeader().AllowAnyMethod().SetPreflightMaxAge(TimeSpan.FromHours(1));
    }));

// Errors (including unhandled exceptions outside Development) are returned as RFC 7807 problem
// details without stack traces or exception messages.
builder.Services.AddProblemDetails();

builder.Services.AddOpenApi();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
    app.UseHttpLogging();
}
else
{
    app.UseExceptionHandler();
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseStatusCodePages();
app.UseCors(); // Before authentication and rate limiting, so the website can read 401 and 429 responses.
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter(); // After authorization: the AI limit is per user.
app.MapControllers();
app.Run();