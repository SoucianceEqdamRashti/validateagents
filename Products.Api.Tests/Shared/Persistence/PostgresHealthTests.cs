using System.Net;
using Xunit;

public sealed class PostgresHealthTests : ProductEndpointTest
{
    [Fact]
    public async Task Health_returns_ok_when_postgres_is_available()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
