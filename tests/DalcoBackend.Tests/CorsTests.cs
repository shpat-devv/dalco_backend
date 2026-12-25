namespace DalcoBackend.Tests;

/// <summary>Browsers only let the configured website (Frontend:Url) call the API.</summary>
public class CorsTests(ApiFactory factory) : ApiTestBase(factory)
{
    private const string AllowOrigin = "Access-Control-Allow-Origin";

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task The_website_may_send_authorized_requests(string method)
    {
        using var response = await Preflight(ApiFactory.FrontendUrl, method);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(ApiFactory.FrontendUrl, Assert.Single(response.Headers.GetValues(AllowOrigin)));
        Assert.Contains("authorization", response.Headers.GetValues("Access-Control-Allow-Headers").Single());
        Assert.Contains(method, response.Headers.GetValues("Access-Control-Allow-Methods").Single());
    }

    [Fact]
    public async Task Other_websites_are_not_allowed()
    {
        using var response = await Preflight("https://evil.example.test", "PUT");
        Assert.False(response.Headers.Contains(AllowOrigin));
    }

    [Fact]
    public async Task The_website_can_read_a_401_so_it_can_refresh_the_token()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/user");
        request.Headers.Add("Origin", ApiFactory.FrontendUrl);
        using var response = await Api.Http.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(ApiFactory.FrontendUrl, Assert.Single(response.Headers.GetValues(AllowOrigin)));
    }

    private async Task<HttpResponseMessage> Preflight(string origin, string method)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/project/1");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
        return await Api.Http.SendAsync(request);
    }
}
