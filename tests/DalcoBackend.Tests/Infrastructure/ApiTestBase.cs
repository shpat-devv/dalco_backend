namespace DalcoBackend.Tests.Infrastructure;

/// <summary>
/// Each test class gets one API instance and database (shared by its tests, which run one at a time).
/// Test classes run in parallel. Tests create their own users with unique names, so they don't depend
/// on each other or on order.
/// </summary>
public abstract class ApiTestBase(ApiFactory factory) : IClassFixture<ApiFactory>
{
    protected ApiFactory Factory { get; } = factory;
    protected Api Api { get; } = factory.Api;
}
