using DalcoBackend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DalcoBackend.Tests;

public class ProgressTests(ApiFactory factory) : ApiTestBase(factory)
{
    private const string Reminder = "Update due";
    private const string NoUpdate = "No update";

    [Fact]
    public async Task Workers_who_reported_in_the_period_are_not_reminded()
    {
        var s = await Scenario.Create(Api);
        await Api.NewReport(s.Worker1, s.TaskId);

        await EndPeriod(s.TaskId);

        Assert.Empty(Factory.Emails.To(s.Worker1, Reminder));
        Assert.Single(Factory.Emails.To(s.Worker2, Reminder));
        Assert.Empty(Factory.Emails.To(s.Supervisor, NoUpdate));
        Assert.Equal(0, await Missed(s));
    }

    [Fact]
    public async Task A_report_from_an_earlier_period_does_not_count()
    {
        var s = await Scenario.Create(Api);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);
        var old = DateTime.UtcNow.AddDays(-8);
        await Factory.WithDb(db => db.Reports.Where(r => r.Id == reportId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.CreatedAt, old)));

        await EndPeriod(s.TaskId);

        Assert.Single(Factory.Emails.To(s.Worker1, Reminder));
        Assert.Equal(1, await Missed(s));
    }

    [Fact]
    public async Task Silence_goes_to_the_supervisor_then_also_the_owner_and_a_report_resets_it()
    {
        var s = await Scenario.Create(Api);

        await EndPeriod(s.TaskId);
        Assert.Single(Factory.Emails.To(s.Supervisor, NoUpdate));
        Assert.Empty(Factory.Emails.To(s.Owner, NoUpdate));

        await EndPeriod(s.TaskId);
        Assert.Equal(2, Factory.Emails.To(s.Supervisor, NoUpdate).Length);
        Assert.Single(Factory.Emails.To(s.Owner, NoUpdate));
        Assert.Equal(2, await Missed(s));

        await Api.NewReport(s.Worker2, s.TaskId);
        Assert.Equal(0, await Missed(s));
    }

    [Fact]
    public async Task Without_a_supervisor_the_owner_is_told_at_once()
    {
        var s = await Scenario.Create(Api);
        (await Api.Delete("/api/user", s.Supervisor.AccessToken)).Expect(HttpStatusCode.NoContent);

        await EndPeriod(s.TaskId);

        Assert.Single(Factory.Emails.To(s.Owner, NoUpdate));
    }

    [Fact]
    public async Task Project_progress_puts_silent_tasks_first()
    {
        var s = await Scenario.Create(Api);
        var done = await Api.NewTask(s.Owner, s.ProjectId, s.Supervisor, s.Worker1);
        (await Api.Patch($"/api/task/{done}/progress", new { progress = 100, completed = true }, s.Owner.AccessToken))
            .Expect(HttpStatusCode.OK);
        var silent = await Api.NewTask(s.Owner, s.ProjectId, s.Supervisor, s.Worker1);
        await EndPeriod(silent);
        await Api.NewReport(s.Worker1, s.TaskId);

        var body = (await Api.Get($"/api/project/{s.ProjectId}/progress", s.Owner.AccessToken)).Expect(HttpStatusCode.OK).Body;

        Assert.Equal(3, body.GetProperty("taskCount").GetInt32());
        Assert.Equal(1, body.GetProperty("tasksCompleted").GetInt32());
        Assert.Equal(1, body.GetProperty("tasksBehind").GetInt32());
        Assert.Equal(33, body.GetProperty("averageProgress").GetInt32());
        var tasks = body.GetProperty("tasks").EnumerateArray().ToArray();
        Assert.Equal([silent, s.TaskId, done], tasks.Select(t => t.GetProperty("taskId").GetInt32()));
        Assert.Equal(1, tasks[1].GetProperty("reportCount").GetInt32());
        Assert.EndsWith("Z", tasks[1].GetProperty("lastReportAt").GetString());
    }

    [Fact]
    public async Task Project_progress_is_for_the_owner_and_works_without_tasks()
    {
        var s = await Scenario.Create(Api);
        var url = $"/api/project/{s.ProjectId}/progress";
        (await Api.Get(url, s.Supervisor.AccessToken)).Expect(HttpStatusCode.Forbidden);
        (await Api.Get(url, s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);

        var empty = await Api.NewProject(s.Owner);
        var body = (await Api.Get($"/api/project/{empty}/progress", s.Owner.AccessToken)).Expect(HttpStatusCode.OK).Body;
        Assert.Equal(0, body.GetProperty("taskCount").GetInt32());
    }

    [Fact]
    public async Task Skills_are_saved_and_validated()
    {
        var s = await Scenario.Create(Api);
        object Body(string[] skills) => new
        {
            name = "Wiring", goal = "Check the wiring.", updateFrequency = 7, progress = 0, completed = false,
            projectId = s.ProjectId, supervisorId = s.Supervisor.Id, workerIds = new[] { s.Worker1.Id }, requiredSkills = skills
        };

        var id = (await Api.Post("/api/task", Body(["Electrical safety", " electrical safety ", "Reporting"]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.Created).Id;
        var skills = (await Api.Get($"/api/task/{id}", s.Worker1.AccessToken)).Body.GetProperty("requiredSkills");
        Assert.Equal(["Electrical safety", "Reporting"], skills.EnumerateArray().Select(e => e.GetString()));

        (await Api.Post("/api/task", Body([" "]), s.Owner.AccessToken)).Expect(HttpStatusCode.BadRequest);
        (await Api.Post("/api/task", Body([new string('x', 51)]), s.Owner.AccessToken)).Expect(HttpStatusCode.BadRequest);
        (await Api.Post("/api/task", Body(Enumerable.Range(0, 11).Select(i => $"s{i}").ToArray()), s.Owner.AccessToken))
            .Expect(HttpStatusCode.BadRequest);
    }

    private async Task<int> Missed(Scenario s) =>
        (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Body.GetProperty("missedUpdates").GetInt32();

    private async Task EndPeriod(int taskId)
    {
        var justNow = DateTime.UtcNow.AddSeconds(-1);
        await Factory.WithDb(db => db.Tasks.Where(t => t.Id == taskId)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.NextUpdateDueAt, justNow)));
        await Factory.Services.GetRequiredService<TaskDueRunner>().RunDueAsync();
        await Factory.Services.GetRequiredService<EmailOutboxRunner>().SendPendingAsync();
    }
}
