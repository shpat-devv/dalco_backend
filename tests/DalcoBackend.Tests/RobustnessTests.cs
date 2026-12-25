using System.Text.Json;

namespace DalcoBackend.Tests;

/// <summary>Edge cases that used to give wrong data or a 500.</summary>
public class RobustnessTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task Times_read_from_the_database_are_marked_as_utc()
    {
        var s = await Scenario.Create(Api);

        var task = (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK).Body;
        var project = (await Api.Get($"/api/project/{s.ProjectId}", s.Owner.AccessToken)).Expect(HttpStatusCode.OK).Body;

        // Without the "Z", JavaScript clients read the value as local time.
        AssertUtc(task.GetProperty("updatedAt"));
        AssertUtc(task.GetProperty("nextUpdateDueAt"));
        AssertUtc(project.GetProperty("updatedAt"));
    }

    [Theory]
    [InlineData(int.MaxValue, 100)]
    [InlineData(int.MaxValue, 50)]
    [InlineData(42949674, 100)] // the offset wraps around to just above 0
    public async Task A_page_far_past_the_end_is_empty(int page, int pageSize)
    {
        var s = await Scenario.Create(Api);

        foreach (var list in new[] { "project", "task" })
            Assert.Empty((await Api.Get($"/api/{list}?page={page}&pageSize={pageSize}", s.Owner.AccessToken))
                .Expect(HttpStatusCode.OK).Ids());
    }

    [Theory]
    [InlineData("Someone <{0}@example.test>")]
    [InlineData("{0},other@example.test")]
    [InlineData("{0} x@example.test")]
    public async Task Register_rejects_an_email_field_that_is_not_a_plain_address(string format)
    {
        var username = Api.UniqueName();
        (await Api.Post("/api/user/register",
                new { username, email = string.Format(format, username), password = TestUser.Password }))
            .Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Errors_with_a_message_are_problem_details()
    {
        var s = await Scenario.Create(Api);

        ApiResponse[] errors =
        [
            (await Api.Post("/api/task", Api.TaskBody(int.MaxValue, s.Supervisor.Id, [s.Worker1.Id]), s.Owner.AccessToken))
                .Expect(HttpStatusCode.BadRequest),
            (await Api.Post("/api/report", Api.ReportBody(int.MaxValue), s.Worker1.AccessToken)).Expect(HttpStatusCode.NotFound),
            (await Api.Post("/api/user/login", new { usernameOrEmail = "nobody", password = "wrong-password" }))
                .Expect(HttpStatusCode.Unauthorized),
            (await Api.Post("/api/user/register",
                new { username = s.Owner.Username, email = s.Owner.Email, password = TestUser.Password }))
                .Expect(HttpStatusCode.Conflict)
        ];

        foreach (var error in errors)
        {
            Assert.Equal("application/problem+json", error.ContentType);
            Assert.False(string.IsNullOrEmpty(error.Body.GetProperty("detail").GetString()));
        }
    }

    [Fact]
    public async Task Concurrent_writes_never_give_a_500()
    {
        for (var round = 0; round < 5; round++)
        {
            var s = await Scenario.Create(Api);
            var added = await Api.NewUser();
            var body = Api.TaskBody(s.ProjectId, s.Supervisor.Id, [s.Worker1.Id, added.Id]);

            var updates = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                Task.Run(() => Api.Put($"/api/task/{s.TaskId}", body, s.Owner.AccessToken))));
            var deletes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                Task.Run(() => Api.Delete($"/api/task/{s.TaskId}", s.Owner.AccessToken))));

            Assert.All(updates.Concat(deletes), r =>
                Assert.True((int)r.Status < 500, $"{(int)r.Status}: {r.Text}"));
        }
    }

    [Fact]
    public async Task Accept_task_works_with_post()
    {
        var s = await Scenario.Create(Api);
        (await Api.Post($"/api/task/{s.TaskId}/accept", null, s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);
        Assert.Equal([s.Worker1.Id], (await Api.Get($"/api/task/{s.TaskId}", s.Owner.AccessToken)).Ints("acceptedWorkerIds"));
    }

    [Fact]
    public async Task Text_the_database_cannot_store_is_a_400()
    {
        var owner = await Api.NewUser();
        (await Api.Post("/api/project", Api.ProjectBody(name: "a\0b"), owner.AccessToken)).Expect(HttpStatusCode.BadRequest);
    }

    private static void AssertUtc(JsonElement time) => Assert.EndsWith("Z", time.GetString());
}
