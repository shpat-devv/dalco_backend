namespace DalcoBackend.Tests;

public class ReportTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task Assigned_worker_creates_a_report()
    {
        var s = await Scenario.Create(Api);

        var created = (await Api.Post("/api/report", Api.ReportBody(s.TaskId, "Done"), s.Worker1.AccessToken))
            .Expect(HttpStatusCode.Created);

        Assert.Equal("Done", created.Body.GetProperty("message").GetString());
        Assert.Equal(s.TaskId, created.Body.GetProperty("taskId").GetInt32());
        Assert.Equal(s.ProjectId, created.Body.GetProperty("projectId").GetInt32());
        Assert.Equal(s.Worker1.Id, created.Body.GetProperty("authorId").GetInt32());
        Assert.EndsWith($"/api/report/{created.Id}", created.Location?.ToString());
    }

    [Fact]
    public async Task Only_assigned_workers_can_report()
    {
        var s = await Scenario.Create(Api);

        // Can see the task but isn't a worker on it: 403.
        (await Api.Post("/api/report", Api.ReportBody(s.TaskId), s.Owner.AccessToken)).Expect(HttpStatusCode.Forbidden);
        (await Api.Post("/api/report", Api.ReportBody(s.TaskId), s.Supervisor.AccessToken)).Expect(HttpStatusCode.Forbidden);
        // Can't see the task: 404.
        (await Api.Post("/api/report", Api.ReportBody(s.TaskId), s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Post("/api/report", Api.ReportBody(2147483647), s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Create_validates_input()
    {
        var s = await Scenario.Create(Api);

        (await Api.Post("/api/report", Api.ReportBody(s.TaskId, ""), s.Worker1.AccessToken)).Expect(HttpStatusCode.BadRequest);
        (await Api.Post("/api/report", Api.ReportBody(s.TaskId, new string('x', 301)), s.Worker1.AccessToken)).Expect(HttpStatusCode.BadRequest);
        (await Api.Post("/api/report", Api.ReportBody(0), s.Worker1.AccessToken)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Author_owner_and_supervisor_can_read_other_workers_cannot()
    {
        var s = await Scenario.Create(Api);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);

        foreach (var user in new[] { s.Worker1, s.Owner, s.Supervisor })
        {
            (await Api.Get($"/api/report/{reportId}", user.AccessToken)).Expect(HttpStatusCode.OK);
            Assert.Contains(reportId, (await Api.Get("/api/report", user.AccessToken)).Ids());
        }
        foreach (var user in new[] { s.Worker2, s.Outsider })
        {
            (await Api.Get($"/api/report/{reportId}", user.AccessToken)).Expect(HttpStatusCode.NotFound);
            Assert.DoesNotContain(reportId, (await Api.Get("/api/report", user.AccessToken)).Ids());
        }
    }

    [Fact]
    public async Task List_filters_by_task_and_pages()
    {
        var s = await Scenario.Create(Api);
        var otherTask = await Api.NewTask(s.Owner, s.ProjectId, s.Supervisor, s.Worker1);
        var r1 = await Api.NewReport(s.Worker1, s.TaskId);
        var r2 = await Api.NewReport(s.Worker2, s.TaskId);
        var r3 = await Api.NewReport(s.Worker1, otherTask);

        Assert.Equal([r1, r2], (await Api.Get($"/api/report?taskId={s.TaskId}", s.Owner.AccessToken)).Ids());
        Assert.Equal([r3], (await Api.Get($"/api/report?taskId={otherTask}", s.Owner.AccessToken)).Ids());
        Assert.Equal([r2], (await Api.Get($"/api/report?pageSize=1&page=2", s.Owner.AccessToken)).Ids());
    }

    [Fact]
    public async Task Only_the_author_can_delete()
    {
        var s = await Scenario.Create(Api);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);

        (await Api.Delete($"/api/report/{reportId}", s.Owner.AccessToken)).Expect(HttpStatusCode.Forbidden);
        (await Api.Delete($"/api/report/{reportId}", s.Supervisor.AccessToken)).Expect(HttpStatusCode.Forbidden);
        (await Api.Delete($"/api/report/{reportId}", s.Worker2.AccessToken)).Expect(HttpStatusCode.NotFound);

        (await Api.Delete($"/api/report/{reportId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);
        (await Api.Get($"/api/report/{reportId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound);
    }
}
