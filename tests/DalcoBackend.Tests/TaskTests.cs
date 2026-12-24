namespace DalcoBackend.Tests;

public class TaskTests(ApiFactory factory) : ApiTestBase(factory)
{
    // ---------- create ----------

    [Fact]
    public async Task Create_returns_201_with_assignments()
    {
        var owner = await Api.NewUser();
        var supervisor = await Api.NewUser();
        var worker = await Api.NewUser();
        var projectId = await Api.NewProject(owner);

        var created = (await Api.Post("/api/task", Api.TaskBody(projectId, supervisor.Id, [worker.Id]), owner.AccessToken))
            .Expect(HttpStatusCode.Created);

        Assert.Equal(projectId, created.Body.GetProperty("projectId").GetInt32());
        Assert.Equal(supervisor.Id, created.Body.GetProperty("supervisorId").GetInt32());
        Assert.Equal([worker.Id], created.Ints("workerIds"));
        Assert.Empty(created.Ints("acceptedWorkerIds"));
        Assert.EndsWith($"/api/task/{created.Id}", created.Location?.ToString());
    }

    [Fact]
    public async Task A_user_can_supervise_one_task_and_work_on_another()
    {
        var s = await Scenario.Create(Api);

        // Worker 1 supervises a second task, the supervisor of the first task works on it.
        var taskId = await Api.NewTask(s.Owner, s.ProjectId, s.Worker1, s.Supervisor);

        await Api.NewReport(s.Supervisor, taskId);
        (await Api.Patch($"/api/task/{taskId}/progress", new { progress = 10, completed = false }, s.Worker1.AccessToken))
            .Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Create_validates_input()
    {
        var owner = await Api.NewUser();
        var other = await Api.NewUser();
        var projectId = await Api.NewProject(owner);

        object[] invalid =
        [
            Api.TaskBody(projectId, other.Id, []),                       // no workers
            Api.TaskBody(projectId, other.Id, [other.Id, other.Id]),     // duplicate workers
            Api.TaskBody(projectId, other.Id, [0]),                      // invalid worker id
            Api.TaskBody(projectId, other.Id, [other.Id], progress: 50, completed: true), // completed needs 100
            Api.TaskBody(projectId, other.Id, [other.Id], progress: 101),
            Api.TaskBody(projectId, other.Id, [other.Id], updateFrequency: 0),
            Api.TaskBody(projectId, other.Id, [other.Id], name: ""),
            Api.TaskBody(0, other.Id, [other.Id]),
        ];
        foreach (var body in invalid)
            (await Api.Post("/api/task", body, owner.AccessToken)).Expect(HttpStatusCode.BadRequest);

        (await Api.Post("/api/task", Api.TaskBody(projectId, other.Id, [other.Id], progress: 100, completed: true), owner.AccessToken))
            .Expect(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Create_checks_project_and_users()
    {
        var s = await Scenario.Create(Api);
        var outsiderProject = await Api.NewProject(s.Outsider);

        // Unknown or invisible project: 400. Unknown supervisor or worker: 400.
        (await Api.Post("/api/task", Api.TaskBody(2147483647, s.Supervisor.Id, [s.Worker1.Id]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.BadRequest);
        (await Api.Post("/api/task", Api.TaskBody(outsiderProject, s.Supervisor.Id, [s.Worker1.Id]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.BadRequest);
        (await Api.Post("/api/task", Api.TaskBody(s.ProjectId, 2147483647, [s.Worker1.Id]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.BadRequest);
        (await Api.Post("/api/task", Api.TaskBody(s.ProjectId, s.Supervisor.Id, [2147483647]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.BadRequest);

        // Visible but not owned: 403.
        (await Api.Post("/api/task", Api.TaskBody(s.ProjectId, s.Supervisor.Id, [s.Worker1.Id]), s.Supervisor.AccessToken))
            .Expect(HttpStatusCode.Forbidden);
    }

    // ---------- read ----------

    [Fact]
    public async Task Owner_supervisor_and_workers_can_read_outsiders_cannot()
    {
        var s = await Scenario.Create(Api, supervisorVisible: false, workerVisible: false);

        foreach (var user in new[] { s.Owner, s.Supervisor, s.Worker1, s.Worker2 })
        {
            (await Api.Get($"/api/task/{s.TaskId}", user.AccessToken)).Expect(HttpStatusCode.OK);
            Assert.Contains(s.TaskId, (await Api.Get("/api/task", user.AccessToken)).Ids());
        }

        (await Api.Get($"/api/task/{s.TaskId}", s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
        Assert.Empty((await Api.Get("/api/task", s.Outsider.AccessToken)).Ids());
    }

    [Fact]
    public async Task List_filters_by_project_and_pages()
    {
        var owner = await Api.NewUser();
        var worker = await Api.NewUser();
        var projectA = await Api.NewProject(owner);
        var projectB = await Api.NewProject(owner);
        var a1 = await Api.NewTask(owner, projectA, worker, worker);
        var a2 = await Api.NewTask(owner, projectA, worker, worker);
        var b1 = await Api.NewTask(owner, projectB, worker, worker);

        Assert.Equal([a1, a2], (await Api.Get($"/api/task?projectId={projectA}", owner.AccessToken)).Ids());
        Assert.Equal([b1], (await Api.Get($"/api/task?projectId={projectB}", owner.AccessToken)).Ids());
        Assert.Equal([a1], (await Api.Get($"/api/task?projectId={projectA}&pageSize=1", owner.AccessToken)).Ids());
        Assert.Equal([a2], (await Api.Get($"/api/task?projectId={projectA}&pageSize=1&page=2", owner.AccessToken)).Ids());
        (await Api.Get("/api/task?pageSize=101", owner.AccessToken)).Expect(HttpStatusCode.BadRequest);
    }

    // ---------- acceptance ----------

    [Fact]
    public async Task Owner_sees_who_accepted_and_workers_see_their_own_acceptance()
    {
        var s = await Scenario.Create(Api);

        (await Api.Get($"/api/task/{s.TaskId}/accept", s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);

        var asOwner = (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.Equal([s.Worker1.Id], asOwner.Ints("acceptedWorkerIds"));
        Assert.False(asOwner.Body.TryGetProperty("accepted", out _));

        var asWorker1 = (await Api.Get($"/api/task/{s.TaskId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.True(asWorker1.Body.GetProperty("accepted").GetBoolean());
        Assert.False(asWorker1.Body.TryGetProperty("acceptedWorkerIds", out _));

        var asWorker2 = (await Api.Get($"/api/task/{s.TaskId}", s.Worker2.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.False(asWorker2.Body.GetProperty("accepted").GetBoolean());

        // Lists use the same shapes.
        var list = (await Api.Get("/api/task", s.Worker1.AccessToken)).Body.EnumerateArray().Single();
        Assert.True(list.GetProperty("accepted").GetBoolean());
    }

    [Fact]
    public async Task Accepting_twice_is_harmless()
    {
        var s = await Scenario.Create(Api);

        (await Api.Get($"/api/task/{s.TaskId}/accept", s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);
        (await Api.Get($"/api/task/{s.TaskId}/accept", s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Only_assigned_workers_can_accept()
    {
        var s = await Scenario.Create(Api);

        foreach (var user in new[] { s.Owner, s.Supervisor, s.Outsider })
            (await Api.Get($"/api/task/{s.TaskId}/accept", user.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Get("/api/task/2147483647/accept", s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Get($"/api/task/{s.TaskId}/accept")).Expect(HttpStatusCode.Unauthorized);
    }

    // ---------- update ----------

    [Fact]
    public async Task Owner_update_syncs_workers_and_keeps_acceptance_of_remaining_workers()
    {
        var s = await Scenario.Create(Api);
        var newWorker = await Api.NewUser();
        (await Api.Get($"/api/task/{s.TaskId}/accept", s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);
        (await Api.Get($"/api/task/{s.TaskId}/accept", s.Worker2.AccessToken)).Expect(HttpStatusCode.NoContent);

        var updated = (await Api.Put($"/api/task/{s.TaskId}",
                Api.TaskBody(s.ProjectId, s.Supervisor.Id, [s.Worker1.Id, newWorker.Id], progress: 40, name: "Renamed"),
                s.Owner.AccessToken))
            .Expect(HttpStatusCode.OK);

        Assert.Equal("Renamed", updated.Body.GetProperty("name").GetString());
        Assert.Equal(40, updated.Body.GetProperty("progress").GetInt32());
        Assert.Equal(new[] { s.Worker1.Id, newWorker.Id }.Order(), updated.Ints("workerIds"));
        Assert.Equal([s.Worker1.Id], updated.Ints("acceptedWorkerIds"));

        // The removed worker can no longer see the task, the new one can.
        (await Api.Get($"/api/task/{s.TaskId}", s.Worker2.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Get($"/api/task/{s.TaskId}", newWorker.AccessToken)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_the_owner_can_update_or_delete()
    {
        var s = await Scenario.Create(Api);
        var body = Api.TaskBody(s.ProjectId, s.Supervisor.Id, [s.Worker1.Id]);

        foreach (var user in new[] { s.Supervisor, s.Worker1 })
        {
            (await Api.Put($"/api/task/{s.TaskId}", body, user.AccessToken)).Expect(HttpStatusCode.Forbidden);
            (await Api.Delete($"/api/task/{s.TaskId}", user.AccessToken)).Expect(HttpStatusCode.Forbidden);
        }
        (await Api.Put($"/api/task/{s.TaskId}", body, s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Delete($"/api/task/{s.TaskId}", s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Moving_a_task_moves_its_reports()
    {
        var s = await Scenario.Create(Api);
        var otherProject = await Api.NewProject(s.Owner);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);

        (await Api.Put($"/api/task/{s.TaskId}", Api.TaskBody(otherProject, s.Supervisor.Id, [s.Worker1.Id]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.OK);

        var report = (await Api.Get($"/api/report/{reportId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.OK);
        Assert.Equal(otherProject, report.Body.GetProperty("projectId").GetInt32());
    }

    [Fact]
    public async Task Task_cannot_be_moved_into_a_project_the_owner_does_not_own()
    {
        var s = await Scenario.Create(Api);
        var foreignProject = await Api.NewProject(s.Outsider);

        (await Api.Put($"/api/task/{s.TaskId}", Api.TaskBody(foreignProject, s.Supervisor.Id, [s.Worker1.Id]), s.Owner.AccessToken))
            .Expect(HttpStatusCode.BadRequest);
    }

    // ---------- progress ----------

    [Fact]
    public async Task Supervisor_and_owner_can_update_progress()
    {
        var s = await Scenario.Create(Api);

        var bySupervisor = (await Api.Patch($"/api/task/{s.TaskId}/progress", new { progress = 50, completed = false }, s.Supervisor.AccessToken))
            .Expect(HttpStatusCode.OK);
        Assert.Equal(50, bySupervisor.Body.GetProperty("progress").GetInt32());

        var byOwner = (await Api.Patch($"/api/task/{s.TaskId}/progress", new { progress = 100, completed = true }, s.Owner.AccessToken))
            .Expect(HttpStatusCode.OK);
        Assert.True(byOwner.Body.GetProperty("completed").GetBoolean());
    }

    [Fact]
    public async Task Progress_is_validated_and_restricted()
    {
        var s = await Scenario.Create(Api);
        var url = $"/api/task/{s.TaskId}/progress";

        (await Api.Patch(url, new { progress = 50, completed = true }, s.Supervisor.AccessToken)).Expect(HttpStatusCode.BadRequest);
        (await Api.Patch(url, new { progress = -1, completed = false }, s.Supervisor.AccessToken)).Expect(HttpStatusCode.BadRequest);
        (await Api.Patch(url, new { progress = 10, completed = false }, s.Worker1.AccessToken)).Expect(HttpStatusCode.Forbidden);
        (await Api.Patch(url, new { progress = 10, completed = false }, s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
    }

    // ---------- delete ----------

    [Fact]
    public async Task Deleting_a_task_removes_its_reports()
    {
        var s = await Scenario.Create(Api);
        var reportId = await Api.NewReport(s.Worker1, s.TaskId);

        (await Api.Delete($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.NoContent);

        (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Get($"/api/report/{reportId}", s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound);
        Assert.False(await Factory.WithDb(db => Task.FromResult(db.TaskUsers.Any(tu => tu.TaskId == s.TaskId))));
    }
}
