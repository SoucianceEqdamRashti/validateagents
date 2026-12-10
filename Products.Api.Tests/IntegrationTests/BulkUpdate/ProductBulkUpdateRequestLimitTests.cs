using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;
using static ProductOutboxRows;

public sealed class ProductBulkUpdateRequestLimitTests : ProductUpdateTest
{
    [Fact]
    [Trait("Obligation", "PROD-07-SHAPE")]
    public async Task Request_at_the_byte_limit_still_commits()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        factory.UseKestrel(0);
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var product = await SeedProductAsync(inspector, ct);
        var (_, version) = await ReadAsync(client, product.Id, ct);
        var json = JsonSerializer.Serialize(new
        {
            updates = new[] { new { id = product.Id, expectedVersion = version, name = "At byte limit", price = 3m } }
        });
        var body = json.PadRight(256 * 1024);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        using var result = await client.PutAsync("/api/products/bulk", content, ct);

        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("At byte limit", (await ReadAsync(client, product.Id, ct)).Product.Name);
        Assert.Equal(product.Id, Assert.Single(await ReadOutboxAsync(inspector, ct)).ProductId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Obligation", "PROD-07-SHAPE")]
    public async Task Oversized_fixed_length_and_streamed_bodies_are_rejected(bool chunked)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        factory.UseKestrel(0);
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);

        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/products/bulk")
        {
            Content = new StringContent("{\"updates\":" + new string(' ', 256 * 1024) + "[]}",
                Encoding.UTF8, "application/json")
        };
        request.Headers.TransferEncodingChunked = chunked;

        using var result = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, result.StatusCode);
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }
}
