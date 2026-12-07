using System.Net;
using System.Net.Http.Json;
using Xunit;

public sealed class ProductValidationTests : ProductEndpointTest
{
    [Theory]
    [InlineData(" ", 10)]
    [InlineData("Desk Lamp", -1)]
    public async Task Create_rejects_invalid_product(string name, int price)
    {
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        using var response = await client.PostAsJsonAsync(
            "/api/products", new { name, price }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
