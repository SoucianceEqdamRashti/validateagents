using System.Net;
using System.Text.Json;
using Xunit;

public sealed class VersionEndpointTests : ProductEndpointTest
{
    protected override bool RequiresDedicatedContainer => true;

    [Fact]
    public async Task Version_returns_only_unknown_commit_sha_when_postgres_is_unavailable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory(configureApiKey: false);
        using var client = factory.CreateClient();

        await StopDedicatedPostgreSqlAsync(cancellationToken);
        using var health = await client.GetAsync("/health", cancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
        Assert.Empty(health.Headers.WwwAuthenticate);

        using var version = await client.GetAsync("/version", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, version.StatusCode);
        Assert.Empty(version.Headers.WwwAuthenticate);
        Assert.Equal("application/json", version.Content.Headers.ContentType?.MediaType);
        await using var body = await version.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        var property = Assert.Single(document.RootElement.EnumerateObject());
        Assert.Equal("commitSha", property.Name);
        Assert.Equal(JsonValueKind.String, property.Value.ValueKind);
        // Keep the existing test identity for the PROD-04 verification plan. CI also verifies stamped builds.
        var expectedCommit = Environment.GetEnvironmentVariable("PRODUCTS_EXPECTED_RELEASE_COMMIT") ?? "unknown";
        Assert.Equal(expectedCommit, property.Value.GetString());
    }
}
