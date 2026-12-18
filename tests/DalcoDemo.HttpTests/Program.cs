// End-to-end checks for the DalcoDemo API.
//
// 1. Creates a temporary SQLite database, migrates it to just before the supervisor rename, seeds a task
//    through the old Tasks.UserId column, migrates to the latest version and verifies the value survived
//    as SupervisorId.
// 2. Hosts the API in-process against that database (with a throwaway JWT key) and exercises auth,
//    access rules, validation and cascade deletes over HTTP.
// 3. Deletes the database. Never touches DalcoDemo/dalco.db. Exit code 1 if any check fails.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using DalcoDemo.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

var dbPath = Path.Combine(AppContext.BaseDirectory, $"httptests-{Guid.NewGuid():N}.db");
var connectionString = $"Data Source={dbPath}";
var failures = 0;

void Check(string name, bool ok, string? detail = null)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail is null ? "" : $"  -> {detail}")}");
    if (!ok) failures++;
}

try
{
    await CheckSupervisorRenameMigration();
    await RunApiChecks();
}
finally
{
    SqliteConnection.ClearAllPools();
    foreach (var suffix in new[] { "", "-shm", "-wal" })
        File.Delete(dbPath + suffix);
}

Console.WriteLine(failures == 0 ? "\nAll checks passed." : $"\n{failures} check(s) failed.");
return failures == 0 ? 0 : 1;

async Task CheckSupervisorRenameMigration()
{
    await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options);
    var migrator = db.GetService<IMigrator>();

    await migrator.MigrateAsync("20261211100559_test1"); // last migration before the rename
    await db.Database.ExecuteSqlRawAsync("""
        INSERT INTO Users (Id, Username, Email, HashedPass, Role) VALUES (1, 'Legacy', 'Legacy@Example.test', 'x', 'User');
        INSERT INTO Projects (Id, Name, Goal, Type, AIintegration, SupervisorVisable, WorkerVisable, UpdatedAt, UserId)
            VALUES (1, 'p', 'g', 't', 0, 1, 0, '2026-01-01', 1);
        INSERT INTO Tasks (Id, Name, Goal, UpdateFrequency, UpdatedAt, Progress, Completed, ProjectId, UserId)
            VALUES (1, 't', 'g', 1, '2026-01-01', 0, 0, 1, 1);
        """);

    await migrator.MigrateAsync(); // latest

    var supervisorId = await db.Database.SqlQueryRaw<int>("SELECT SupervisorId AS Value FROM Tasks WHERE Id = 1").SingleAsync();
    Check("migration keeps Tasks.UserId as SupervisorId", supervisorId == 1, $"got {supervisorId}");

    var visible = await db.Database.SqlQueryRaw<int>("SELECT SupervisorVisible AS Value FROM Projects WHERE Id = 1").SingleAsync();
    Check("migration keeps renamed visibility column values", visible == 1);

    var username = await db.Database.SqlQueryRaw<string>("SELECT Username AS Value FROM Users WHERE Id = 1").SingleAsync();
    Check("migration normalizes existing usernames", username == "legacy", username);
}

async Task RunApiChecks()
{
    Environment.SetEnvironmentVariable("ConnectionStrings__DalcoDemoContext", connectionString);
    Environment.SetEnvironmentVariable("Jwt__Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)));
    Environment.SetEnvironmentVariable("RateLimiting__AuthPermitPerMinute", "1000");

    await using var factory = new WebApplicationFactory<AppDbContext>() // any type from the API assembly
        .WithWebHostBuilder(b => b.UseEnvironment("Production"));
    var http = factory.CreateClient();
    var run = DateTime.UtcNow.Ticks % 1_000_000_000;

    // ---------- helpers ----------
    async Task<(HttpStatusCode Status, JsonElement Body)> Send(HttpMethod method, string url, string? token = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.Length > 0 && text.TrimStart()[0] is '{' or '[' ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return (response.StatusCode, json);
    }

    async Task<(int Id, string Access, string Refresh)> NewUser(string name)
    {
        var username = $"{name}_{run}";
        var (_, user) = await Send(HttpMethod.Post, "/api/user/register", body: new { username, email = $"{username}@example.test", password = "Password-123" });
        var (_, token) = await Send(HttpMethod.Post, "/api/user/login", body: new { usernameOrEmail = username, password = "Password-123" });
        return (user.GetProperty("id").GetInt32(), token.GetProperty("accessToken").GetString()!, token.GetProperty("refreshToken").GetString()!);
    }

    async Task<int> CreateProject(string token, bool supervisorVisible, bool workerVisible)
    {
        var (_, p) = await Send(HttpMethod.Post, "/api/project", token, new
        {
            name = "Audit", goal = "Goal", type = "Ops", aiIntegration = false, supervisorVisible, workerVisible
        });
        return p.GetProperty("id").GetInt32();
    }

    object TaskBody(int projectId, int supervisorId, int[] workerIds, int progress = 0, bool completed = false) => new
    {
        name = "Task", goal = "Goal", updateFrequency = 7, progress, completed, projectId, supervisorId, workerIds
    };

    // ---------- registration & login ----------
    var regName = $"Reg_{run}";
    var (status, body) = await Send(HttpMethod.Post, "/api/user/register", body: new { username = regName, email = $"{regName}@Example.test", password = "Password-123" });
    Check("register returns 201", status == HttpStatusCode.Created, status.ToString());
    Check("register response has no password hash", body.ValueKind == JsonValueKind.Object && !body.TryGetProperty("hashedPass", out _));
    Check("username stored lower-case", body.GetProperty("username").GetString() == regName.ToLowerInvariant());

    (status, _) = await Send(HttpMethod.Post, "/api/user/register", body: new { username = regName.ToUpperInvariant(), email = $"other_{run}@example.test", password = "Password-123" });
    Check("duplicate username (other case) is 409", status == HttpStatusCode.Conflict, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/user/register", body: new { username = $"other_{run}", email = $"{regName}@EXAMPLE.test", password = "Password-123" });
    Check("duplicate email (other case) is 409", status == HttpStatusCode.Conflict, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/user/register", body: new { username = $"short_{run}", email = $"short_{run}@example.test", password = "short" });
    Check("short password is 400", status == HttpStatusCode.BadRequest, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/user/register", body: new { username = $"a@b_{run}", email = $"at_{run}@example.test", password = "Password-123" });
    Check("'@' in username is 400", status == HttpStatusCode.BadRequest, status.ToString());

    (status, _) = await Send(HttpMethod.Post, "/api/user/login", body: new { usernameOrEmail = $"{regName}@EXAMPLE.TEST", password = "Password-123" });
    Check("login by email is case-insensitive", status == HttpStatusCode.OK, status.ToString());
    var wrongPassword = await http.PostAsJsonAsync("/api/user/login", new { usernameOrEmail = regName, password = "Wrong-password" });
    var unknownUser = await http.PostAsJsonAsync("/api/user/login", new { usernameOrEmail = $"nobody_{run}", password = "Wrong-password" });
    Check("wrong password and unknown user give identical 401",
        wrongPassword.StatusCode == HttpStatusCode.Unauthorized && unknownUser.StatusCode == HttpStatusCode.Unauthorized &&
        await wrongPassword.Content.ReadAsStringAsync() == await unknownUser.Content.ReadAsStringAsync());

    // ---------- tokens ----------
    var owner = await NewUser("owner");
    (status, body) = await Send(HttpMethod.Get, "/api/user", owner.Access);
    Check("GET /api/user returns the current user", status == HttpStatusCode.OK && body.GetProperty("id").GetInt32() == owner.Id);
    (status, _) = await Send(HttpMethod.Get, "/api/user", owner.Refresh);
    Check("refresh token is not accepted as access token", status == HttpStatusCode.Unauthorized, status.ToString());

    (status, body) = await Send(HttpMethod.Post, "/api/user/refresh", body: new { refreshToken = owner.Refresh });
    var rotated = status == HttpStatusCode.OK ? body.GetProperty("refreshToken").GetString()! : "";
    Check("refresh returns a new pair", status == HttpStatusCode.OK && rotated != owner.Refresh, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/user/refresh", body: new { refreshToken = owner.Refresh });
    Check("reusing a rotated refresh token is 401", status == HttpStatusCode.Unauthorized, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/user/refresh", body: new { refreshToken = rotated });
    Check("reuse revoked the newer refresh token too", status == HttpStatusCode.Unauthorized, status.ToString());

    var temp = await NewUser("temp");
    (status, _) = await Send(HttpMethod.Post, "/api/user/logout", body: new { refreshToken = temp.Refresh });
    var (afterLogout, _) = await Send(HttpMethod.Post, "/api/user/refresh", body: new { refreshToken = temp.Refresh });
    Check("logout revokes the refresh token", status == HttpStatusCode.NoContent && afterLogout == HttpStatusCode.Unauthorized);
    (status, _) = await Send(HttpMethod.Delete, "/api/user", temp.Access);
    var (afterDelete, _) = await Send(HttpMethod.Get, "/api/user", temp.Access);
    Check("deleted user's access token is rejected", status == HttpStatusCode.NoContent && afterDelete == HttpStatusCode.Unauthorized);

    // ---------- projects, tasks, reports: access rules ----------
    var supervisor = await NewUser("sup");
    var worker = await NewUser("worker");
    var stranger = await NewUser("stranger");
    var projectId = await CreateProject(owner.Access, supervisorVisible: true, workerVisible: false);

    (status, body) = await Send(HttpMethod.Post, "/api/task", owner.Access, TaskBody(projectId, supervisor.Id, [worker.Id]));
    Check("owner creates task (201)", status == HttpStatusCode.Created, status.ToString());
    var taskId = body.GetProperty("id").GetInt32();

    (status, _) = await Send(HttpMethod.Post, "/api/task", owner.Access, TaskBody(projectId, supervisor.Id, [worker.Id, worker.Id]));
    Check("duplicate worker ids are 400", status == HttpStatusCode.BadRequest, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/task", owner.Access, TaskBody(projectId, supervisor.Id, [worker.Id], progress: 40, completed: true));
    Check("completed with progress < 100 is 400", status == HttpStatusCode.BadRequest, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/task", stranger.Access, TaskBody(projectId, supervisor.Id, [worker.Id]));
    Check("stranger cannot create task in the project", status == HttpStatusCode.BadRequest, status.ToString());

    (status, _) = await Send(HttpMethod.Get, $"/api/project/{projectId}", supervisor.Access);
    Check("supervisor reads project when SupervisorVisible", status == HttpStatusCode.OK, status.ToString());
    (status, _) = await Send(HttpMethod.Get, $"/api/project/{projectId}", worker.Access);
    Check("worker cannot read project when not WorkerVisible (404)", status == HttpStatusCode.NotFound, status.ToString());
    (status, _) = await Send(HttpMethod.Put, $"/api/project/{projectId}", supervisor.Access, new
    {
        name = "Hijack", goal = "g", type = "t", aiIntegration = false, supervisorVisible = true, workerVisible = true
    });
    Check("supervisor cannot edit project (403)", status == HttpStatusCode.Forbidden, status.ToString());
    (status, _) = await Send(HttpMethod.Get, $"/api/project/{projectId}", stranger.Access);
    Check("stranger gets 404 for project", status == HttpStatusCode.NotFound, status.ToString());

    (status, body) = await Send(HttpMethod.Get, $"/api/task/{taskId}", worker.Access);
    Check("worker reads own task", status == HttpStatusCode.OK && body.GetProperty("workerIds")[0].GetInt32() == worker.Id);
    (status, _) = await Send(HttpMethod.Get, $"/api/task/{taskId}", stranger.Access);
    Check("stranger gets 404 for task", status == HttpStatusCode.NotFound, status.ToString());
    (status, _) = await Send(HttpMethod.Put, $"/api/task/{taskId}", worker.Access, TaskBody(projectId, supervisor.Id, [worker.Id]));
    Check("worker cannot edit task (403)", status == HttpStatusCode.Forbidden, status.ToString());
    (status, body) = await Send(new HttpMethod("PATCH"), $"/api/task/{taskId}/progress", supervisor.Access, new { progress = 60, completed = false });
    Check("supervisor updates progress", status == HttpStatusCode.OK && body.GetProperty("progress").GetInt32() == 60, status.ToString());
    (status, _) = await Send(new HttpMethod("PATCH"), $"/api/task/{taskId}/progress", worker.Access, new { progress = 70, completed = false });
    Check("worker cannot update progress (403)", status == HttpStatusCode.Forbidden, status.ToString());

    (status, body) = await Send(HttpMethod.Post, "/api/report", worker.Access, new { message = "m", difficulties = "d", taskId });
    Check("assigned worker creates report (201)", status == HttpStatusCode.Created, status.ToString());
    var reportId = body.GetProperty("id").GetInt32();
    (status, _) = await Send(HttpMethod.Post, "/api/report", supervisor.Access, new { message = "m", difficulties = "d", taskId });
    Check("non-assigned supervisor cannot report (403)", status == HttpStatusCode.Forbidden, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/report", stranger.Access, new { message = "m", difficulties = "d", taskId });
    Check("stranger reporting on invisible task gets 404", status == HttpStatusCode.NotFound, status.ToString());

    (status, _) = await Send(HttpMethod.Get, $"/api/report/{reportId}", owner.Access);
    Check("project owner reads report", status == HttpStatusCode.OK, status.ToString());
    (status, _) = await Send(HttpMethod.Get, $"/api/report/{reportId}", supervisor.Access);
    Check("task supervisor reads report", status == HttpStatusCode.OK, status.ToString());
    (status, _) = await Send(HttpMethod.Get, $"/api/report/{reportId}", stranger.Access);
    Check("stranger gets 404 for report", status == HttpStatusCode.NotFound, status.ToString());
    (status, _) = await Send(HttpMethod.Delete, $"/api/report/{reportId}", owner.Access);
    Check("owner cannot delete someone's report (403)", status == HttpStatusCode.Forbidden, status.ToString());

    // Moving the task to another project keeps the report's ProjectId in sync.
    var project2 = await CreateProject(owner.Access, supervisorVisible: false, workerVisible: false);
    (status, _) = await Send(HttpMethod.Put, $"/api/task/{taskId}", owner.Access, TaskBody(project2, supervisor.Id, [worker.Id], progress: 100, completed: true));
    (_, body) = await Send(HttpMethod.Get, $"/api/report/{reportId}", worker.Access);
    Check("moving a task updates its reports' projectId", status == HttpStatusCode.OK && body.GetProperty("projectId").GetInt32() == project2);

    // ---------- paging & validation ----------
    await CreateProject(owner.Access, false, false);
    (status, body) = await Send(HttpMethod.Get, "/api/project?page=1&pageSize=1", owner.Access);
    Check("paging returns pageSize items", status == HttpStatusCode.OK && body.GetArrayLength() == 1);
    (status, _) = await Send(HttpMethod.Get, "/api/project?pageSize=1000", owner.Access);
    Check("pageSize above 100 is 400", status == HttpStatusCode.BadRequest, status.ToString());
    (status, _) = await Send(HttpMethod.Post, "/api/project", owner.Access, new
    {
        name = "  ", goal = "g", type = "t", aiIntegration = false, supervisorVisible = false, workerVisible = false
    });
    Check("blank project name is 400", status == HttpStatusCode.BadRequest, status.ToString());

    // ---------- cascades ----------
    (status, _) = await Send(HttpMethod.Delete, "/api/user", supervisor.Access);
    (_, body) = await Send(HttpMethod.Get, $"/api/task/{taskId}", owner.Access);
    Check("deleting the supervisor keeps the task, supervisorId null",
        status == HttpStatusCode.NoContent && body.GetProperty("supervisorId").ValueKind == JsonValueKind.Null);

    (status, _) = await Send(HttpMethod.Delete, $"/api/project/{project2}", owner.Access);
    var (taskAfter, _) = await Send(HttpMethod.Get, $"/api/task/{taskId}", owner.Access);
    var (reportAfter, _) = await Send(HttpMethod.Get, $"/api/report/{reportId}", worker.Access);
    Check("deleting a project deletes its tasks and reports",
        status == HttpStatusCode.NoContent && taskAfter == HttpStatusCode.NotFound && reportAfter == HttpStatusCode.NotFound);

    (status, _) = await Send(HttpMethod.Delete, "/api/user", owner.Access);
    (_, body) = await Send(HttpMethod.Get, $"/api/project/{projectId}", stranger.Access);
    using var scope = factory.Services.CreateScope();
    var remaining = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
        .Projects.CountAsync(p => p.UserId == owner.Id);
    Check("deleting a user deletes their projects", status == HttpStatusCode.NoContent && remaining == 0);
}
