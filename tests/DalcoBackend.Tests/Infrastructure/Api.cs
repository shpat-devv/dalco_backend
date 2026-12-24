using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace DalcoBackend.Tests.Infrastructure;

public sealed record TestUser(int Id, string Username, string Email, string AccessToken, string RefreshToken)
{
    public const string Password = "Test-Password-123";
}

public sealed record ApiResponse(HttpStatusCode Status, string Text, string? ContentType, Uri? Location)
{
    public JsonElement Body => Text.Length == 0 ? default : JsonDocument.Parse(Text).RootElement;

    public int Id => Body.GetProperty("id").GetInt32();

    /// <summary>Asserts the status code, showing the response body when it does not match.</summary>
    public ApiResponse Expect(HttpStatusCode expected)
    {
        Assert.True(Status == expected, $"Expected {(int)expected} {expected}, got {(int)Status} {Status}: {Text}");
        return this;
    }

    public int[] Ints(string property) =>
        Body.GetProperty(property).EnumerateArray().Select(e => e.GetInt32()).Order().ToArray();

    public int[] Ids() => Body.EnumerateArray().Select(e => e.GetProperty("id").GetInt32()).Order().ToArray();
}

/// <summary>Thin HTTP helper over the in-memory API plus builders for common test data.</summary>
public sealed class Api(HttpClient http)
{
    public HttpClient Http => http;

    public async Task<ApiResponse> Send(HttpMethod method, string url, string? token = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        using var response = await http.SendAsync(request);
        return new ApiResponse(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(),
            response.Content.Headers.ContentType?.MediaType,
            response.Headers.Location);
    }

    public Task<ApiResponse> Get(string url, string? token = null) => Send(HttpMethod.Get, url, token);
    public Task<ApiResponse> Post(string url, object? body, string? token = null) => Send(HttpMethod.Post, url, token, body);
    public Task<ApiResponse> Put(string url, object body, string? token = null) => Send(HttpMethod.Put, url, token, body);
    public Task<ApiResponse> Patch(string url, object body, string? token = null) => Send(HttpMethod.Patch, url, token, body);
    public Task<ApiResponse> Delete(string url, string? token = null) => Send(HttpMethod.Delete, url, token);

    // ---------- users ----------

    /// <summary>A unique username: at most 20 characters, as the API requires.</summary>
    public static string UniqueName(string prefix = "u") => $"{prefix}_{Guid.NewGuid():N}"[..Math.Min(20, prefix.Length + 13)];

    public async Task<TestUser> NewUser(string prefix = "u")
    {
        var username = UniqueName(prefix);
        var email = $"{username}@example.test";

        var user = (await Post("/api/user/register", new { username, email, password = TestUser.Password }))
            .Expect(HttpStatusCode.Created);
        var token = await Login(username);

        return new TestUser(user.Id, username, email,
            token.Body.GetProperty("accessToken").GetString()!,
            token.Body.GetProperty("refreshToken").GetString()!);
    }

    public async Task<ApiResponse> Login(string usernameOrEmail, string password = TestUser.Password) =>
        (await Post("/api/user/login", new { usernameOrEmail, password })).Expect(HttpStatusCode.OK);

    // ---------- projects ----------

    public static object ProjectBody(string name = "Field audit", bool supervisorVisible = true, bool workerVisible = true) => new
    {
        name,
        goal = "Inspect the facilities and report the results.",
        type = "Operations",
        supervisorVisible,
        workerVisible
    };

    public async Task<int> NewProject(TestUser owner, bool supervisorVisible = true, bool workerVisible = true) =>
        (await Post("/api/project", ProjectBody(supervisorVisible: supervisorVisible, workerVisible: workerVisible), owner.AccessToken))
        .Expect(HttpStatusCode.Created).Id;

    // ---------- tasks ----------

    public static object TaskBody(int projectId, int supervisorId, int[] workerIds,
        int progress = 0, bool completed = false, string name = "Initial inspection", int updateFrequency = 7) => new
    {
        name,
        goal = "Inspect the facilities and document their condition.",
        updateFrequency,
        progress,
        completed,
        projectId,
        supervisorId,
        workerIds
    };

    public async Task<int> NewTask(TestUser owner, int projectId, TestUser supervisor, params TestUser[] workers) =>
        (await Post("/api/task", TaskBody(projectId, supervisor.Id, workers.Select(w => w.Id).ToArray()), owner.AccessToken))
        .Expect(HttpStatusCode.Created).Id;

    // ---------- reports ----------

    public static object ReportBody(int taskId, string message = "Inspected the main building.") => new
    {
        message,
        difficulties = "Some areas were closed for maintenance.",
        taskId
    };

    public async Task<int> NewReport(TestUser worker, int taskId) =>
        (await Post("/api/report", ReportBody(taskId), worker.AccessToken)).Expect(HttpStatusCode.Created).Id;
}

/// <summary>An owner with one project and one task, a supervisor and two workers on it, and an outsider.</summary>
public sealed record Scenario(
    TestUser Owner, TestUser Supervisor, TestUser Worker1, TestUser Worker2, TestUser Outsider,
    int ProjectId, int TaskId)
{
    public static async Task<Scenario> Create(Api api, bool supervisorVisible = true, bool workerVisible = true)
    {
        var owner = await api.NewUser("own");
        var supervisor = await api.NewUser("sup");
        var worker1 = await api.NewUser("wk1");
        var worker2 = await api.NewUser("wk2");
        var outsider = await api.NewUser("out");
        var projectId = await api.NewProject(owner, supervisorVisible, workerVisible);
        var taskId = await api.NewTask(owner, projectId, supervisor, worker1, worker2);
        return new Scenario(owner, supervisor, worker1, worker2, outsider, projectId, taskId);
    }
}
