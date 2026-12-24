namespace DalcoBackend.Tests;

public class ProjectTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task Create_returns_201_with_location_and_owner()
    {
        var owner = await Api.NewUser();

        var created = (await Api.Post("/api/project", Api.ProjectBody("Audit"), owner.AccessToken))
            .Expect(HttpStatusCode.Created);

        Assert.Equal("Audit", created.Body.GetProperty("name").GetString());
        Assert.Equal(owner.Id, created.Body.GetProperty("ownerId").GetInt32());
        Assert.EndsWith($"/api/project/{created.Id}", created.Location?.ToString());
        (await Api.Get(created.Location!.PathAndQuery, owner.AccessToken)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Create_needs_authentication()
    {
        (await Api.Post("/api/project", Api.ProjectBody())).Expect(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("", "goal", "type")]
    [InlineData("name", "", "type")]
    [InlineData("name", "goal", "")]
    [InlineData("This project name is intentionally longer than fifty chars", "goal", "type")]
    public async Task Create_and_update_validate_input(string name, string goal, string type)
    {
        var owner = await Api.NewUser();
        var projectId = await Api.NewProject(owner);
        var body = new { name, goal, type, supervisorVisible = true, workerVisible = true };

        (await Api.Post("/api/project", body, owner.AccessToken)).Expect(HttpStatusCode.BadRequest);
        (await Api.Put($"/api/project/{projectId}", body, owner.AccessToken)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Owner_can_update_and_delete()
    {
        var owner = await Api.NewUser();
        var projectId = await Api.NewProject(owner);

        var updated = (await Api.Put($"/api/project/{projectId}",
                Api.ProjectBody("Renamed", supervisorVisible: false, workerVisible: false), owner.AccessToken))
            .Expect(HttpStatusCode.OK);
        Assert.Equal("Renamed", updated.Body.GetProperty("name").GetString());
        Assert.False(updated.Body.GetProperty("supervisorVisible").GetBoolean());

        (await Api.Delete($"/api/project/{projectId}", owner.AccessToken)).Expect(HttpStatusCode.NoContent);
        (await Api.Get($"/api/project/{projectId}", owner.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Delete($"/api/project/{projectId}", owner.AccessToken)).Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Unknown_project_returns_404()
    {
        var user = await Api.NewUser();

        (await Api.Get("/api/project/2147483647", user.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Put("/api/project/2147483647", Api.ProjectBody(), user.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Delete("/api/project/2147483647", user.AccessToken)).Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Outsider_gets_404_for_read_and_write()
    {
        var s = await Scenario.Create(Api);

        (await Api.Get($"/api/project/{s.ProjectId}", s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Put($"/api/project/{s.ProjectId}", Api.ProjectBody(), s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Delete($"/api/project/{s.ProjectId}", s.Outsider.AccessToken)).Expect(HttpStatusCode.NotFound);
        Assert.DoesNotContain(s.ProjectId, (await Api.Get("/api/project", s.Outsider.AccessToken)).Ids());
    }

    [Fact]
    public async Task Supervisor_and_worker_who_can_see_the_project_get_403_on_write()
    {
        var s = await Scenario.Create(Api);

        foreach (var user in new[] { s.Supervisor, s.Worker1 })
        {
            (await Api.Put($"/api/project/{s.ProjectId}", Api.ProjectBody(), user.AccessToken)).Expect(HttpStatusCode.Forbidden);
            (await Api.Delete($"/api/project/{s.ProjectId}", user.AccessToken)).Expect(HttpStatusCode.Forbidden);
        }
        (await Api.Get($"/api/project/{s.ProjectId}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Visibility_flags_control_who_sees_the_project(bool supervisorVisible, bool workerVisible)
    {
        var s = await Scenario.Create(Api, supervisorVisible, workerVisible);

        await AssertVisible(s.Owner, true);
        await AssertVisible(s.Supervisor, supervisorVisible);
        await AssertVisible(s.Worker1, workerVisible);
        await AssertVisible(s.Outsider, false);

        async Task AssertVisible(TestUser user, bool visible)
        {
            (await Api.Get($"/api/project/{s.ProjectId}", user.AccessToken))
                .Expect(visible ? HttpStatusCode.OK : HttpStatusCode.NotFound);
            Assert.Equal(visible, (await Api.Get("/api/project", user.AccessToken)).Ids().Contains(s.ProjectId));
        }
    }

    [Fact]
    public async Task List_is_paged()
    {
        var owner = await Api.NewUser();
        var ids = new List<int>();
        for (var i = 0; i < 3; i++)
            ids.Add(await Api.NewProject(owner));

        var page1 = (await Api.Get("/api/project?page=1&pageSize=2", owner.AccessToken)).Expect(HttpStatusCode.OK).Ids();
        var page2 = (await Api.Get("/api/project?page=2&pageSize=2", owner.AccessToken)).Expect(HttpStatusCode.OK).Ids();
        var page3 = (await Api.Get("/api/project?page=3&pageSize=2", owner.AccessToken)).Expect(HttpStatusCode.OK).Ids();

        Assert.Equal(ids.Take(2), page1);
        Assert.Equal(ids.Skip(2), page2);
        Assert.Empty(page3);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    public async Task List_rejects_invalid_paging(string query)
    {
        var user = await Api.NewUser();
        (await Api.Get($"/api/project?{query}", user.AccessToken)).Expect(HttpStatusCode.BadRequest);
    }
}
