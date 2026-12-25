using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DalcoBackend.Data;
using DalcoBackend.Services;

namespace DalcoBackend.Controllers;

// Pages behind the links in emails. Anonymous: the signed token in the link is the authorization.
// GET only shows a button and POST makes the change, because mail scanners open every link in an email.
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("link")]
public class LinkController(AppDbContext db, EmailLinks links, IOptions<FrontendOptions> frontend) : ControllerBase
{
    [HttpGet("verify-email")]
    public async Task<ContentResult> VerifyEmail([FromQuery] string? token)
    {
        var userId = await links.ReadVerifyEmailAsync(token);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null)
            return InvalidLink();

        return user.EmailVerifiedAt is not null
            ? EmailConfirmed()
            : Page("Confirm your email", $"Is {user.Email} your email address?", button: "Confirm email");
    }

    [HttpPost("verify-email")]
    public async Task<ContentResult> ConfirmVerifyEmail([FromQuery] string? token)
    {
        var userId = await links.ReadVerifyEmailAsync(token);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null)
            return InvalidLink();

        user.EmailVerifiedAt ??= DateTime.UtcNow;
        await db.SaveChangesAsync();
        return EmailConfirmed();
    }

    [HttpGet("accept-task")]
    public async Task<ContentResult> AcceptTask([FromQuery] string? token)
    {
        var assignmentId = await links.ReadAcceptTaskAsync(token);
        var invitation = await (
            from tu in db.TaskUsers
            join t in db.Tasks on tu.TaskId equals t.Id
            where tu.Id == assignmentId
            select new { t.Name, t.Goal, tu.Accepted }).FirstOrDefaultAsync();
        if (invitation is null)
            return InvalidLink();

        return invitation.Accepted
            ? TaskAccepted()
            : Page(invitation.Name, invitation.Goal, button: "Accept task");
    }

    [HttpPost("accept-task")]
    public async Task<ContentResult> ConfirmAcceptTask([FromQuery] string? token)
    {
        var assignmentId = await links.ReadAcceptTaskAsync(token);
        var assignment = await db.TaskUsers.FirstOrDefaultAsync(tu => tu.Id == assignmentId);
        if (assignment is null)
            return InvalidLink();

        assignment.Accepted = true;
        await db.SaveChangesAsync();
        return TaskAccepted();
    }

    private ContentResult EmailConfirmed() => Page("Email confirmed", "Your email address is confirmed. You can log in now.", loginLink: true);
    private ContentResult TaskAccepted() => Page("Task accepted", "You have accepted this task.");

    // Also when the user, task or assignment has been deleted since.
    private ContentResult InvalidLink() =>
        Page("Link not valid", "This link has expired or is no longer valid.", status: StatusCodes.Status400BadRequest);

    private ContentResult Page(string title, string message, string? button = null, bool loginLink = false, int status = StatusCodes.Status200OK)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer"; // The URL contains the token.
        Response.Headers.ContentSecurityPolicy =
            "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'";

        // Without an action the form posts back to the same URL, token included.
        var form = button is null
            ? ""
            : $"""<form method="post"><button>{WebUtility.HtmlEncode(button)}</button></form>""";
        var login = loginLink && frontend.Value.Origin is { } origin
            ? $"""<p><a href="{WebUtility.HtmlEncode(origin)}/login">Go to login</a></p>"""
            : "";
        return new ContentResult
        {
            StatusCode = status,
            ContentType = "text/html; charset=utf-8",
            Content = $$"""
                <!DOCTYPE html>
                <html lang="en">
                <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>{{WebUtility.HtmlEncode(title)}} - Dalco</title>
                <style>
                body { font-family: sans-serif; line-height: 1.5; max-width: 560px; margin: 15vh auto; padding: 0 16px; overflow-wrap: anywhere }
                button { font: inherit; padding: 10px 18px; background: #1f5fbf; color: #fff; border: 0; border-radius: 4px; cursor: pointer }
                </style>
                </head>
                <body>
                <h1>{{WebUtility.HtmlEncode(title)}}</h1>
                <p>{{WebUtility.HtmlEncode(message)}}</p>
                {{form}}
                {{login}}
                </body>
                </html>
                """
        };
    }
}
