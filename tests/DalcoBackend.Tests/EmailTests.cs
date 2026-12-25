using System.Text.Json;
using DalcoBackend.Models;
using DalcoBackend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Resend;

namespace DalcoBackend.Tests;

public class TaskEmailTests(ApiFactory factory) : ApiTestBase(factory)
{
    private const string Invitation = "You're invited";
    private const string Reminder = "Update due";

    [Fact]
    public async Task Creating_a_task_invites_every_worker_and_only_them()
    {
        var s = await Scenario.Create(Api);
        await SendPending();

        foreach (var worker in new[] { s.Worker1, s.Worker2 })
        {
            var email = Assert.Single(Factory.Emails.To(worker, Invitation));
            Assert.Contains("Initial inspection", email.Subject);
            Assert.Contains(s.Owner.Username, email.TextBody);
        }
        foreach (var other in new[] { s.Owner, s.Supervisor, s.Outsider })
            Assert.Empty(Factory.Emails.To(other, Invitation));
    }

    [Fact]
    public async Task Updating_a_task_invites_only_added_workers()
    {
        var s = await Scenario.Create(Api);
        (await Api.Put($"/api/task/{s.TaskId}",
            Api.TaskBody(s.ProjectId, s.Supervisor.Id, [s.Worker1.Id, s.Outsider.Id]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.OK);
        await SendPending();

        Assert.Single(Factory.Emails.To(s.Worker1, Invitation));
        Assert.Single(Factory.Emails.To(s.Outsider, Invitation));
    }

    [Fact]
    public async Task Invitation_link_accepts_for_that_worker_only_after_the_button_is_pressed()
    {
        var s = await Scenario.Create(Api);
        await SendPending();
        var link = FakeEmailSender.Link(Factory.Emails.To(s.Worker1, Invitation).Single());

        var page = (await Api.Get(link)).Expect(HttpStatusCode.OK);
        Assert.Equal("text/html", page.ContentType);
        Assert.Contains("<button>Accept task</button>", page.Text);
        Assert.Empty(await Accepted());

        (await Api.Post(link, null)).Expect(HttpStatusCode.OK);
        Assert.Equal([s.Worker1.Id], await Accepted());

        async Task<int[]> Accepted() =>
            (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK).Ints("acceptedWorkerIds");
    }

    [Fact]
    public async Task Invitation_link_stops_working_when_the_worker_is_unassigned()
    {
        var s = await Scenario.Create(Api);
        await SendPending();
        var link = FakeEmailSender.Link(Factory.Emails.To(s.Worker1, Invitation).Single());

        (await Api.Put($"/api/task/{s.TaskId}",
            Api.TaskBody(s.ProjectId, s.Supervisor.Id, [s.Worker2.Id]), s.Owner.AccessToken)).Expect(HttpStatusCode.OK);

        (await Api.Get(link)).Expect(HttpStatusCode.BadRequest);
        (await Api.Post(link, null)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Names_are_encoded_in_the_html()
    {
        var s = await Scenario.Create(Api);
        (await Api.Post("/api/task",
            Api.TaskBody(s.ProjectId, s.Supervisor.Id, [s.Outsider.Id], name: "<img src=x>\r\nBcc: a"), s.Owner.AccessToken))
            .Expect(HttpStatusCode.Created);
        await SendPending();

        var email = Factory.Emails.To(s.Outsider, Invitation).Single();
        Assert.DoesNotContain("<img", email.HtmlBody);
        Assert.DoesNotContain(email.Subject, char.IsControl);
        Assert.DoesNotContain("<img", (await Api.Get(FakeEmailSender.Link(email))).Text);
    }

    [Fact]
    public async Task Workers_get_one_reminder_when_the_task_is_due()
    {
        var s = await Scenario.Create(Api);
        var past = DateTime.UtcNow.AddHours(-1);
        await Factory.WithDb(db => db.Tasks.Where(t => t.Id == s.TaskId)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.NextUpdateDueAt, past)));

        var runner = Factory.Services.GetRequiredService<TaskDueRunner>();
        await runner.RunDueAsync();
        await runner.RunDueAsync();
        await SendPending();

        Assert.Single(Factory.Emails.To(s.Worker1, Reminder));
        Assert.Single(Factory.Emails.To(s.Worker2, Reminder));
        Assert.Empty(Factory.Emails.To(s.Owner, Reminder));
        Assert.Empty(Factory.Emails.To(s.Supervisor, Reminder));
    }

    [Fact]
    public async Task Failed_email_is_kept_and_retried_later_with_the_same_key()
    {
        var address = $"{Api.UniqueName()}@example.test";
        Factory.Emails.FailFor[address] = true;
        (await Api.Post("/api/user/register",
            new { username = Api.UniqueName(), email = address, password = TestUser.Password })).Expect(HttpStatusCode.Created);
        await SendPending();

        var queued = await Factory.WithDb(db => db.OutboxEmails.SingleAsync(e => e.To == address));
        Assert.Equal(1, queued.Attempts);
        Assert.True(queued.NextAttemptAt > DateTime.UtcNow);

        Factory.Emails.FailFor.Clear();
        await SendPending(); // not due yet
        Assert.Empty(Factory.Emails.To(address));

        await MakeDue(address, attempts: 1);
        await SendPending();
        Assert.Equal(queued.IdempotencyKey, Assert.Single(Factory.Emails.To(address)).IdempotencyKey);
        Assert.False(await Factory.WithDb(db => db.OutboxEmails.AnyAsync(e => e.To == address)));
    }

    [Fact]
    public async Task Email_is_dropped_after_the_last_attempt()
    {
        var address = $"{Api.UniqueName()}@example.test";
        Factory.Emails.FailFor[address] = true;
        (await Api.Post("/api/user/register",
            new { username = Api.UniqueName(), email = address, password = TestUser.Password })).Expect(HttpStatusCode.Created);
        await SendPending();

        await MakeDue(address, attempts: EmailOutboxRunner.MaxAttempts - 1);
        await SendPending();

        Assert.False(await Factory.WithDb(db => db.OutboxEmails.AnyAsync(e => e.To == address)));
    }

    private Task SendPending() => Factory.Services.GetRequiredService<EmailOutboxRunner>().SendPendingAsync();

    private Task<int> MakeDue(string address, int attempts)
    {
        var past = DateTime.UtcNow.AddMinutes(-1);
        return Factory.WithDb(db => db.OutboxEmails.Where(e => e.To == address).ExecuteUpdateAsync(set => set
            .SetProperty(e => e.NextAttemptAt, past)
            .SetProperty(e => e.Attempts, attempts)));
    }
}

public sealed class VerifiedEmailApiFactory : ApiFactory
{
    protected override bool RequireVerifiedEmail => true;
}

public class EmailVerificationTests(VerifiedEmailApiFactory factory) : IClassFixture<VerifiedEmailApiFactory>
{
    private const string Verification = "Confirm your email";
    private readonly Api _api = factory.Api;

    [Fact]
    public async Task Login_is_blocked_until_the_emailed_link_is_confirmed()
    {
        var (username, email) = await Register();
        var link = FakeEmailSender.Link(Assert.Single(await Sent(email)));

        (await Login(username)).Expect(HttpStatusCode.Forbidden);
        (await Login(username, "Wrong-Password-1")).Expect(HttpStatusCode.Unauthorized); // doesn't reveal the account

        // Opening the link (as mail scanners do) isn't enough.
        Assert.Contains("<button>Confirm email</button>", (await _api.Get(link)).Expect(HttpStatusCode.OK).Text);
        (await Login(username)).Expect(HttpStatusCode.Forbidden);

        var confirmed = (await _api.Post(link, null)).Expect(HttpStatusCode.OK);
        Assert.Contains($"href=\"{ApiFactory.FrontendUrl}/login\"", confirmed.Text);
        var token = (await Login(username)).Expect(HttpStatusCode.OK).Body.GetProperty("accessToken").GetString()!;
        Assert.True((await _api.Get("/api/user", token)).Expect(HttpStatusCode.OK).Body.GetProperty("emailVerified").GetBoolean());
    }

    [Fact]
    public async Task Link_tokens_only_work_for_their_own_purpose()
    {
        var (_, email) = await Register();
        var link = FakeEmailSender.Link(Assert.Single(await Sent(email)));
        var token = link[(link.IndexOf('=') + 1)..];

        (await _api.Get("/api/user", token)).Expect(HttpStatusCode.Unauthorized);
        (await _api.Post($"/link/accept-task?token={token}", null)).Expect(HttpStatusCode.BadRequest);
        (await _api.Post($"/link/verify-email?token={token[..^4]}AAAA", null)).Expect(HttpStatusCode.BadRequest);
        (await _api.Post("/link/verify-email", null)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Resend_sends_at_most_once_a_minute_and_never_reveals_accounts()
    {
        var (_, email) = await Register();

        await Resend(email); // registered just now
        Assert.Single(await Sent(email));

        var earlier = DateTime.UtcNow.AddMinutes(-2);
        await factory.WithDb(db => db.Users.Where(u => u.Email == email)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.VerificationSentAt, earlier)));
        await Resend(email.ToUpperInvariant());
        await Resend(email);
        var emails = await Sent(email);
        Assert.Equal(2, emails.Length);

        // Once verified, nothing more is sent.
        (await _api.Post(FakeEmailSender.Link(emails[1]), null)).Expect(HttpStatusCode.OK);
        await factory.WithDb(db => db.Users.Where(u => u.Email == email)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.VerificationSentAt, earlier)));
        await Resend(email);
        Assert.Equal(2, (await Sent(email)).Length);

        await Resend("nobody@example.test");
    }

    private async Task<(string Username, string Email)> Register()
    {
        var username = Api.UniqueName();
        var email = $"{username}@example.test";
        (await _api.Post("/api/user/register", new { username, email, password = TestUser.Password }))
            .Expect(HttpStatusCode.Created);
        return (username, email);
    }

    private Task<ApiResponse> Login(string usernameOrEmail, string password = TestUser.Password) =>
        _api.Post("/api/user/login", new { usernameOrEmail, password });

    private async Task Resend(string email) =>
        (await _api.Post("/api/user/resend-verification", new { email })).Expect(HttpStatusCode.Accepted);

    private async Task<OutboxEmail[]> Sent(string email)
    {
        await factory.Services.GetRequiredService<EmailOutboxRunner>().SendPendingAsync();
        return factory.Emails.To(email, Verification);
    }
}

/// <summary>The real Resend client against a stubbed HTTP connection.</summary>
public class ResendEmailSenderTests
{
    [Fact]
    public async Task Sends_the_email_with_api_key_and_idempotency_key()
    {
        var http = new StubHandler(HttpStatusCode.OK, """{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794"}""");
        var email = Email("worker@dalco.dev");

        await Sender(http).SendAsync(email, CancellationToken.None);

        var (request, body) = Assert.Single(http.Requests);
        Assert.Equal("https://api.resend.com/emails", request.RequestUri!.ToString());
        Assert.Equal("Bearer re_test", request.Headers.Authorization!.ToString());
        Assert.Equal(email.IdempotencyKey.ToString(), request.Headers.GetValues("Idempotency-Key").Single());
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Contains("sender@dalco.dev", json.GetProperty("from").GetString());
        Assert.Contains("worker@dalco.dev", json.GetProperty("to").ToString());
        Assert.Equal("<p>Hi</p>", json.GetProperty("html").GetString());
        Assert.Equal("Hi", json.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Throws_when_resend_refuses_so_the_email_is_retried()
    {
        var http = new StubHandler(HttpStatusCode.TooManyRequests,
            """{"statusCode":429,"name":"rate_limit_exceeded","message":"Too many requests"}""");

        await Assert.ThrowsAsync<ResendException>(() =>
            Sender(http).SendAsync(Email("worker@dalco.dev"), CancellationToken.None));
    }

    [Theory]
    [InlineData("a@example.test")]
    [InlineData("a@example.com")]
    public async Task Skips_reserved_test_domains(string address)
    {
        var http = new StubHandler(HttpStatusCode.OK, "{}");

        await Sender(http).SendAsync(Email(address), CancellationToken.None);

        Assert.Empty(http.Requests);
    }

    private static OutboxEmail Email(string to) => new() { To = to, Subject = "Hello", HtmlBody = "<p>Hi</p>", TextBody = "Hi" };

    private static ResendEmailSender Sender(HttpMessageHandler handler) => new(
        ResendClient.Create(new ResendClientOptions { ApiToken = "re_test", ThrowExceptions = true }, new HttpClient(handler)),
        Options.Create(new EmailOptions { From = "Dalco <sender@dalco.dev>" }),
        NullLogger<ResendEmailSender>.Instance);

    private sealed class StubHandler(HttpStatusCode status, string response) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(response, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
