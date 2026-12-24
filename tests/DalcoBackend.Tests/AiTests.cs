using System.Text.Json;
using DalcoBackend.Dtos;
using DalcoBackend.Models;
using DalcoBackend.Services;
using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Tests;

public abstract class AiTestBase : ApiTestBase
{
    protected FakeProjectAi Ai => Factory.Ai;

    // The fake is shared by the tests of a class, which run one at a time.
    protected AiTestBase(ApiFactory factory) : base(factory)
    {
        Ai.SuggestionInputs.Clear();
        Ai.AnalysisInputs.Clear();
        Ai.Suggest = _ => [Draft()];
        Ai.Analyse = _ => FakeProjectAi.DefaultAnalysis;
    }

    protected static TaskSuggestion Draft(string name = "Inspect roof", string goal = "Photos of every section.",
        int updateFrequency = 7, params string[] skills) => new(name, goal, updateFrequency, skills, "Needed first.");

    protected async Task<Scenario> NewScenario(bool aiEnabled = true, bool supervisorVisible = true)
    {
        var s = await Scenario.Create(Api, supervisorVisible);
        if (aiEnabled)
            await SetAi(s, supervisorVisible);
        return s;
    }

    private async Task SetAi(Scenario s, bool supervisorVisible) =>
        (await Api.Put($"/api/project/{s.ProjectId}", new
        {
            name = "Field audit", goal = "Inspect the facilities.", type = "Operations", supervisorVisible,
            workerVisible = true, description = "Three buildings.", aiEnabled = true
        }, s.Owner.AccessToken)).Expect(HttpStatusCode.OK);
}

public class TaskSuggestionTests(ApiFactory factory) : AiTestBase(factory)
{
    private static string Url(Scenario s) => $"/api/project/{s.ProjectId}/task-suggestions";

    [Fact]
    public async Task Owner_gets_drafts_and_nothing_is_saved()
    {
        var s = await NewScenario();
        Ai.Suggest = _ => [Draft(skills: ["Roofing", "roofing ", "", new string('x', 51)])];

        var drafts = (await Api.Post(Url(s), new { instructions = "Start small", count = 3 }, s.Owner.AccessToken))
            .Expect(HttpStatusCode.OK).Body.EnumerateArray().ToArray();

        var draft = Assert.Single(drafts);
        Assert.Equal("Inspect roof", draft.GetProperty("name").GetString());
        Assert.Equal(["Roofing"], draft.GetProperty("requiredSkills").EnumerateArray().Select(e => e.GetString()));
        var input = Assert.Single(Ai.SuggestionInputs);
        Assert.Equal("Three buildings.", input.Project.Description);
        Assert.Equal("Initial inspection", Assert.Single(input.ExistingTasks).Name);
        Assert.Equal("Start small", input.OwnerInstructions);
        Assert.Equal([s.TaskId], (await Api.Get($"/api/task?projectId={s.ProjectId}", s.Owner.AccessToken)).Ids());
    }

    [Fact]
    public async Task Drafts_that_could_not_be_saved_are_left_out()
    {
        var s = await NewScenario();
        Ai.Suggest = _ =>
        [
            Draft(name: new string('x', 51)), Draft(goal: new string('x', 301)), Draft(name: " "),
            Draft(updateFrequency: 0), Draft(updateFrequency: 366), Draft(name: "Good 1"), Draft(name: "Good 2"), Draft(name: "Good 3")
        ];

        var drafts = (await Api.Post(Url(s), new { count = 2 }, s.Owner.AccessToken)).Expect(HttpStatusCode.OK).Body;
        Assert.Equal(["Good 1", "Good 2"], drafts.EnumerateArray().Select(d => d.GetProperty("name").GetString()));

        Ai.Suggest = _ => [Draft(name: "")];
        (await Api.Post(Url(s), new { }, s.Owner.AccessToken)).Expect(HttpStatusCode.BadGateway);
    }

    [Fact]
    public async Task Only_the_owner_and_only_when_switched_on()
    {
        var s = await NewScenario();
        (await Api.Post(Url(s), new { }, s.Supervisor.AccessToken)).Expect(HttpStatusCode.Forbidden);
        (await Api.Post(Url(s), new { }, s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Post(Url(s), new { })).Expect(HttpStatusCode.Unauthorized);
        (await Api.Post(Url(s), new { count = 11 }, s.Owner.AccessToken)).Expect(HttpStatusCode.BadRequest);

        var off = await NewScenario(aiEnabled: false);
        (await Api.Post(Url(off), new { }, off.Owner.AccessToken)).Expect(HttpStatusCode.Conflict);
        Assert.Empty(Ai.SuggestionInputs);
    }

    [Fact]
    public async Task Provider_failure_is_a_503_with_a_message()
    {
        var s = await NewScenario();
        Ai.Suggest = _ => throw AiException.Unavailable();

        var error = (await Api.Post(Url(s), new { }, s.Owner.AccessToken)).Expect(HttpStatusCode.ServiceUnavailable);

        Assert.Equal("application/problem+json", error.ContentType);
        Assert.Contains("AI is not available", error.Body.GetProperty("detail").GetString());
    }
}

public class TaskAnalysisTests(ApiFactory factory) : AiTestBase(factory)
{
    private static string Url(Scenario s) => $"/api/task/{s.TaskId}/analysis";

    [Fact]
    public async Task Supervisor_analyses_all_reports_without_exposing_people()
    {
        var s = await NewScenario();
        var r1 = await Api.NewReport(s.Worker2, s.TaskId);
        var r2 = await Api.NewReport(s.Worker1, s.TaskId);
        var r3 = await Api.NewReport(s.Worker2, s.TaskId);
        Ai.Analyse = _ => FakeProjectAi.DefaultAnalysis with
        {
            SuggestedProgress = 140, Blockers = [new Blocker("Closed areas", [r1, 999999, r1])]
        };

        var created = (await Api.Post(Url(s), null, s.Supervisor.AccessToken)).Expect(HttpStatusCode.Created);

        var input = Assert.Single(Ai.AnalysisInputs).Input;
        Assert.Equal([r1, r2, r3], input.Reports.Select(r => r.Id));
        Assert.Equal(["Worker 1", "Worker 2", "Worker 1"], input.Reports.Select(r => r.Worker));
        Assert.All(input.Reports, r => Assert.NotNull(r.Date));
        var sent = JsonSerializer.Serialize(input);
        foreach (var user in new[] { s.Owner, s.Supervisor, s.Worker1, s.Worker2 })
            Assert.DoesNotContain(user.Username, sent);

        Assert.Equal("OnTrack", created.Body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, created.Body.GetProperty("suggestedProgress").ValueKind); // 140 is not a percentage
        Assert.Equal([r1], created.Body.GetProperty("blockers")[0].GetProperty("reportIds").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(3, created.Body.GetProperty("reportCount").GetInt32());
        // Stored the same way, for the owner too, and the task itself didn't change.
        var stored = (await Api.Get($"{Url(s)}/{created.Id}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.Equal("Closed areas", stored.Body.GetProperty("blockers")[0].GetProperty("text").GetString());
        Assert.Equal(0, await Progress(s));
    }

    [Fact]
    public async Task Workers_and_outsiders_have_no_access()
    {
        var s = await NewScenario();
        await Api.NewReport(s.Worker1, s.TaskId);
        var id = (await Api.Post(Url(s), null, s.Owner.AccessToken)).Expect(HttpStatusCode.Created).Id;
        var review = new { progress = 10, completed = false };

        foreach (var (user, status) in new[] { (s.Worker1, HttpStatusCode.Forbidden), (s.Outsider, HttpStatusCode.NotFound) })
        {
            (await Api.Post(Url(s), null, user.AccessToken)).Expect(status);
            (await Api.Get(Url(s), user.AccessToken)).Expect(status);
            (await Api.Get($"{Url(s)}/{id}", user.AccessToken)).Expect(status);
            (await Api.Patch($"{Url(s)}/{id}/review", review, user.AccessToken)).Expect(status);
        }
    }

    [Fact]
    public async Task Unchanged_input_returns_the_same_analysis_and_a_new_report_a_new_one()
    {
        var s = await NewScenario();
        await Api.NewReport(s.Worker1, s.TaskId);
        var first = (await Api.Post(Url(s), null, s.Owner.AccessToken)).Expect(HttpStatusCode.Created).Id;

        Assert.Equal(first, (await Api.Post(Url(s), null, s.Supervisor.AccessToken)).Expect(HttpStatusCode.OK).Id);
        Assert.Single(Ai.AnalysisInputs);

        await Api.NewReport(s.Worker1, s.TaskId);
        var second = (await Api.Post(Url(s), null, s.Owner.AccessToken)).Expect(HttpStatusCode.Created).Id;
        Assert.Equal(40, Ai.AnalysisInputs[1].Previous!.SuggestedProgress);
        var list = (await Api.Get(Url(s), s.Owner.AccessToken)).Body.EnumerateArray().Select(a => a.GetProperty("id").GetInt32());
        Assert.Equal([second, first], list);
    }

    [Fact]
    public async Task Without_reports_ai_is_not_asked()
    {
        var s = await NewScenario();

        var created = (await Api.Post(Url(s), null, s.Supervisor.AccessToken)).Expect(HttpStatusCode.Created);

        Assert.Equal("NotEnoughInformation", created.Body.GetProperty("status").GetString());
        Assert.Empty(Ai.AnalysisInputs);
    }

    [Fact]
    public async Task A_project_hidden_from_supervisors_is_not_used()
    {
        var s = await NewScenario(supervisorVisible: false);
        await Api.NewReport(s.Worker1, s.TaskId);

        var created = (await Api.Post(Url(s), null, s.Owner.AccessToken)).Expect(HttpStatusCode.Created);

        Assert.Null(Assert.Single(Ai.AnalysisInputs).Input.Project);
        Assert.Equal(JsonValueKind.Null, created.Body.GetProperty("alignment").ValueKind);
    }

    [Fact]
    public async Task Switched_off_or_failing_ai_saves_nothing()
    {
        var off = await NewScenario(aiEnabled: false);
        await Api.NewReport(off.Worker1, off.TaskId);
        (await Api.Post(Url(off), null, off.Owner.AccessToken)).Expect(HttpStatusCode.Conflict);
        Assert.Empty(Ai.AnalysisInputs);

        var s = await NewScenario();
        await Api.NewReport(s.Worker1, s.TaskId);
        Ai.Analyse = _ => throw AiException.BadAnswer();
        (await Api.Post(Url(s), null, s.Owner.AccessToken)).Expect(HttpStatusCode.BadGateway);
        Assert.Empty((await Api.Get(Url(s), s.Owner.AccessToken)).Ids());
    }

    [Fact]
    public async Task Review_sets_the_progress_the_person_entered()
    {
        var s = await NewScenario();
        await Api.NewReport(s.Worker1, s.TaskId);
        var first = (await Api.Post(Url(s), null, s.Supervisor.AccessToken)).Expect(HttpStatusCode.Created).Id;

        (await Api.Patch($"{Url(s)}/{first}/review", new { progress = 50, completed = true }, s.Supervisor.AccessToken))
            .Expect(HttpStatusCode.BadRequest);
        var reviewed = (await Api.Patch($"{Url(s)}/{first}/review",
                new { progress = 30, completed = false, note = "Roof isn't done." }, s.Supervisor.AccessToken))
            .Expect(HttpStatusCode.OK);

        Assert.Equal(s.Supervisor.Id, reviewed.Body.GetProperty("reviewedByUserId").GetInt32());
        Assert.Equal("Roof isn't done.", reviewed.Body.GetProperty("reviewNote").GetString());
        Assert.Equal(30, await Progress(s));
        var latest = (await Api.Get($"/api/project/{s.ProjectId}/progress", s.Owner.AccessToken))
            .Body.GetProperty("tasks")[0].GetProperty("latestAnalysis");
        Assert.True(latest.GetProperty("reviewed").GetBoolean());
        Assert.Equal("OnTrack", latest.GetProperty("status").GetString());

        // Once there is a newer analysis, the old one can't set the progress any more.
        await Api.NewReport(s.Worker1, s.TaskId);
        (await Api.Post(Url(s), null, s.Supervisor.AccessToken)).Expect(HttpStatusCode.Created);
        (await Api.Patch($"{Url(s)}/{first}/review", new { progress = 90, completed = false }, s.Owner.AccessToken))
            .Expect(HttpStatusCode.Conflict);
        Assert.Equal(30, await Progress(s));
    }

    [Fact]
    public async Task Analyses_survive_the_supervisors_account_and_go_with_the_task()
    {
        var s = await NewScenario();
        await Api.NewReport(s.Worker1, s.TaskId);
        var id = (await Api.Post(Url(s), null, s.Supervisor.AccessToken)).Expect(HttpStatusCode.Created).Id;

        (await Api.Delete("/api/user", s.Supervisor.AccessToken)).Expect(HttpStatusCode.NoContent);
        (await Api.Get($"{Url(s)}/{id}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK);

        (await Api.Delete($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.NoContent);
        Assert.False(await Factory.WithDb(db => db.TaskAnalyses.AnyAsync(a => a.Id == id)));
    }

    private async Task<int> Progress(Scenario s) =>
        (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Body.GetProperty("progress").GetInt32();
}

public sealed class LowAiLimitFactory : ApiFactory
{
    protected override int AiPermitPerHour => 2;
}

public class AiRateLimitTests(LowAiLimitFactory factory) : IClassFixture<LowAiLimitFactory>
{
    [Fact]
    public async Task The_limit_is_per_user()
    {
        var s = await Scenario.Create(factory.Api);
        async Task<HttpStatusCode> Ask(TestUser user) =>
            (await factory.Api.Post($"/api/task/{s.TaskId}/analysis", null, user.AccessToken)).Status;

        Assert.Equal(HttpStatusCode.Conflict, await Ask(s.Owner)); // AI is off, but it counts.
        Assert.Equal(HttpStatusCode.Conflict, await Ask(s.Owner));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Ask(s.Owner));
        Assert.Equal(HttpStatusCode.Conflict, await Ask(s.Supervisor));
    }
}
