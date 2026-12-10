using System.Net;
using System.Text;
using Xunit;
using static ProductOutboxRows;

public sealed class ProductBulkUpdateRequestLimitTests : ProductUpdateTest
{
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
