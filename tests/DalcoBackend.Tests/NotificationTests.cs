using DalcoBackend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DalcoBackend.Tests;

public class NotificationTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task New_task_is_due_after_its_update_frequency_and_not_before()
    {
        var s = await Scenario.Create(Api); // every 7 days
        AssertDueInDays(7, await DueAt(s.TaskId));

        await RunDue();

        Assert.Empty(await Notifications(s.Worker1));
    }

    [Fact]
    public async Task Only_the_workers_are_notified_once_per_period()
    {
        var s = await Scenario.Create(Api);
        var dueAt = await MakeDue(s.TaskId, TimeSpan.FromHours(1));

        await RunDue();
        await RunDue();

        var notification = Assert.Single(await Notifications(s.Worker1));
        Assert.Equal(s.TaskId, notification.GetProperty("taskId").GetInt32());
        Assert.Equal("Initial inspection", notification.GetProperty("taskName").GetString());
        Assert.Single(await Notifications(s.Worker2));
        Assert.Empty(await Notifications(s.Owner));
        Assert.Empty(await Notifications(s.Supervisor));
        Assert.Equal(dueAt.AddDays(7), await DueAt(s.TaskId));

        await MakeDue(s.TaskId, TimeSpan.FromHours(1));
        await RunDue();
        Assert.Equal(2, (await Notifications(s.Worker1)).Length);
    }

    [Fact]
    public async Task Missed_periods_give_one_notification()
    {
        var s = await Scenario.Create(Api);
        var dueAt = await MakeDue(s.TaskId, TimeSpan.FromDays(15));

        await RunDue();
        await RunDue();

        Assert.Single(await Notifications(s.Worker1));
        Assert.Equal(dueAt.AddDays(21), await DueAt(s.TaskId));
    }

    [Fact]
    public async Task Concurrent_runners_notify_once()
    {
        var s = await Scenario.Create(Api);
        await MakeDue(s.TaskId, TimeSpan.FromHours(1));

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(RunDue)));

        Assert.Single(await Notifications(s.Worker1));
    }

    [Fact]
    public async Task Marking_as_read_hides_it_from_the_unread_list_and_is_private()
    {
        var s = await Scenario.Create(Api);
        await MakeDue(s.TaskId, TimeSpan.FromHours(1));
        await RunDue();
        var id = (await Notifications(s.Worker1)).Single().GetProperty("id").GetInt32();

        (await Api.Patch($"/api/notification/{id}/read", new { }, s.Worker2.AccessToken)).Expect(HttpStatusCode.NotFound);
        (await Api.Patch($"/api/notification/{id}/read", new { }, s.Worker1.AccessToken)).Expect(HttpStatusCode.NoContent);

        Assert.Empty(await Notifications(s.Worker1, "?unreadOnly=true"));
        Assert.Single(await Notifications(s.Worker1));
        Assert.Single(await Notifications(s.Worker2, "?unreadOnly=true"));
        (await Api.Get("/api/notification")).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Changing_the_frequency_restarts_the_period_but_other_edits_do_not()
    {
        var s = await Scenario.Create(Api);
        var original = await DueAt(s.TaskId);

        await Update(s, name: "Renamed");
        Assert.Equal(original, await DueAt(s.TaskId));

        await Update(s, updateFrequency: 2);
        AssertDueInDays(2, await DueAt(s.TaskId));
    }

    [Fact]
    public async Task Completed_task_does_not_notify_until_reopened()
    {
        var s = await Scenario.Create(Api);
        await MakeDue(s.TaskId, TimeSpan.FromHours(1));

        (await Api.Patch($"/api/task/{s.TaskId}/progress", new { progress = 100, completed = true }, s.Supervisor.AccessToken))
            .Expect(HttpStatusCode.OK);
        await RunDue();
        Assert.Null(await DueAt(s.TaskId));
        Assert.Empty(await Notifications(s.Worker1));

        (await Api.Patch($"/api/task/{s.TaskId}/progress", new { progress = 50, completed = false }, s.Supervisor.AccessToken))
            .Expect(HttpStatusCode.OK);
        AssertDueInDays(7, await DueAt(s.TaskId));
    }

    [Fact]
    public async Task Unassigned_worker_loses_notifications_and_the_others_keep_theirs()
    {
        var s = await Scenario.Create(Api);
        await MakeDue(s.TaskId, TimeSpan.FromHours(1));
        await RunDue();

        await Update(s, workerIds: [s.Worker2.Id]);

        Assert.Empty(await Notifications(s.Worker1));
        Assert.Single(await Notifications(s.Worker2));
    }

    [Theory]
    [InlineData("task")]
    [InlineData("project")]
    [InlineData("owner")]
    public async Task Deleting_the_task_project_or_owner_removes_schedule_and_notifications(string what)
    {
        var s = await Scenario.Create(Api);
        await MakeDue(s.TaskId, TimeSpan.FromHours(1));
        await RunDue();
        var ids = (await Notifications(s.Worker1)).Concat(await Notifications(s.Worker2))
            .Select(n => n.GetProperty("id").GetInt32()).ToArray();
        Assert.Equal(2, ids.Length);

        var url = what switch
        {
            "task" => $"/api/task/{s.TaskId}",
            "project" => $"/api/project/{s.ProjectId}",
            _ => "/api/user"
        };
        (await Api.Delete(url, s.Owner.AccessToken)).Expect(HttpStatusCode.NoContent);
        await RunDue();

        Assert.False(await Factory.WithDb(db => db.Tasks.AnyAsync(t => t.Id == s.TaskId)));
        Assert.Equal(0, await Factory.WithDb(db => db.TaskNotifications.CountAsync(n => ids.Contains(n.Id))));
    }

    private Task RunDue() => Factory.Services.GetRequiredService<TaskDueRunner>().RunDueAsync();

    private async Task<System.Text.Json.JsonElement[]> Notifications(TestUser user, string query = "") =>
        (await Api.Get($"/api/notification{query}", user.AccessToken)).Expect(HttpStatusCode.OK)
        .Body.EnumerateArray().ToArray();

    private async Task Update(Scenario s, string name = "Initial inspection", int updateFrequency = 7, int[]? workerIds = null) =>
        (await Api.Put($"/api/task/{s.TaskId}",
            Api.TaskBody(s.ProjectId, s.Supervisor.Id, workerIds ?? [s.Worker1.Id, s.Worker2.Id],
                name: name, updateFrequency: updateFrequency),
            s.Owner.AccessToken)).Expect(HttpStatusCode.OK);

    private Task<DateTime?> DueAt(int taskId) =>
        Factory.WithDb(db => db.Tasks.Where(t => t.Id == taskId).Select(t => t.NextUpdateDueAt).SingleAsync());

    private static void AssertDueInDays(int days, DateTime? dueAt) =>
        Assert.InRange(dueAt!.Value, DateTime.UtcNow.AddDays(days).AddMinutes(-5), DateTime.UtcNow.AddDays(days));

    // Moves the due time into the past instead of waiting for days.
    private async Task<DateTime> MakeDue(int taskId, TimeSpan ago)
    {
        var dueAt = DateTime.UtcNow - ago;
        await Factory.WithDb(db => db.Tasks.Where(t => t.Id == taskId)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.NextUpdateDueAt, dueAt)));
        return (await DueAt(taskId))!.Value; // As stored: PostgreSQL keeps microseconds.
    }
}

public sealed class PollingApiFactory : ApiFactory
{
    protected override int TaskPollSeconds => 1;
}

public class NotificationPollingTests(PollingApiFactory factory) : IClassFixture<PollingApiFactory>
{
    [Fact]
    public async Task Due_tasks_are_picked_up_in_the_background()
    {
        var s = await Scenario.Create(factory.Api);
        var past = DateTime.UtcNow.AddMinutes(-1);
        await factory.WithDb(db => db.Tasks.Where(t => t.Id == s.TaskId)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.NextUpdateDueAt, past)));

        var count = 0;
        for (var i = 0; i < 100 && count == 0; i++)
        {
            await Task.Delay(100);
            count = (await factory.Api.Get("/api/notification", s.Worker1.AccessToken)).Ids().Length;
        }

        Assert.Equal(1, count);
    }
}
