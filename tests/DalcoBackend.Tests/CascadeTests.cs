using Microsoft.EntityFrameworkCore;

namespace DalcoBackend.Tests;

/// <summary>Deletes are cascaded by database foreign keys (AppDbContext.OnModelCreating), not by controller code.</summary>
public class CascadeTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task Deleting_a_project_removes_its_tasks_assignments_and_reports()
    {
        var s = await Scenario.Create(Api);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);

        (await Api.Delete($"/api/project/{s.ProjectId}", s.Owner.AccessToken)).Expect(HttpStatusCode.NoContent);

        (await Api.Get($"/api/task/{s.TaskId}", s.Supervisor.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Get($"/api/report/{reportId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound);
        Assert.Equal(0, await Factory.WithDb(db => db.TaskUsers.CountAsync(tu => tu.TaskId == s.TaskId)));
    }

    [Fact]
    public async Task Deleting_the_owner_removes_their_projects_and_everything_in_them()
    {
        var s = await Scenario.Create(Api);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);

        (await Api.Delete("/api/user", s.Owner.AccessToken)).Expect(HttpStatusCode.NoContent);

        Assert.False(await Factory.WithDb(db => db.Projects.AnyAsync(p => p.Id == s.ProjectId)));
        (await Api.Get($"/api/task/{s.TaskId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Get($"/api/report/{reportId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound);
        Assert.False(await Factory.WithDb(db => db.RefreshTokens.AnyAsync(rt => rt.UserId == s.Owner.Id)));
    }

    [Fact]
    public async Task Deleting_the_supervisor_keeps_the_task_without_a_supervisor()
    {
        var s = await Scenario.Create(Api);

        (await Api.Delete("/api/user", s.Supervisor.AccessToken)).Expect(HttpStatusCode.NoContent);

        var task = (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, task.Body.GetProperty("supervisorId").ValueKind);

        // The owner can assign a new supervisor.
        var newSupervisor = await Api.NewUser();
        (await Api.Put($"/api/task/{s.TaskId}", Api.TaskBody(s.ProjectId, newSupervisor.Id, [s.Worker1.Id, s.Worker2.Id]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Deleting_a_worker_removes_their_assignment_and_reports()
    {
        var s = await Scenario.Create(Api);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);

        (await Api.Delete("/api/user", s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);

        var task = (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.Equal([s.Worker2.Id], task.Ints("workerIds"));
        (await Api.Get($"/api/report/{reportId}", s.Owner.AccessToken)).Expect(HttpStatusCode.NotFound);
    }
}
