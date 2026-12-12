using System.Net;
using Xunit;

public sealed partial class ProductLookupTests : ProductEndpointTest
{
    [Fact]
    public async Task Get_returns_problem_details_for_missing_product()
    {
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        using var response = await client.GetAsync("/api/products/1", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
