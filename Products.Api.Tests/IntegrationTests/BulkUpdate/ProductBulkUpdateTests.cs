using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductBulkUpdateTests : ProductUpdateTest
{
    private const string BulkPath = "/api/products/bulk";

    [Fact]
    [Trait("Obligation", "PROD-07-VALIDATION")]
    public async Task OpenApi_explains_bulk_versions_rejection_order_and_request_limit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var operation = document.RootElement.GetProperty("paths").GetProperty(BulkPath).GetProperty("put");
        Assert.True(operation.GetProperty("security")[0].TryGetProperty("ApiKey", out _));
        var description = operation.GetProperty("description").GetString();
        Assert.Contains("ETags returned by GET", description);
        Assert.Contains("first missing or stale product in request order", description);
        Assert.Contains("256 KiB", description);
        var responses = operation.GetProperty("responses");
        foreach (var statusCode in new[] { "200", "400", "401", "404", "412", "413" })
            Assert.True(responses.TryGetProperty(statusCode, out _), $"Bulk update should document {statusCode}.");
    }

    [Fact]
    [Trait("Obligation", "PROD-07-COMMIT")]
    [Trait("Obligation", "PROD-07-CONFLICT")]
    public async Task Current_batch_commits_in_request_order_and_replaying_original_tags_changes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = await SeedProductAsync(inspector, ct);
        var second = await SeedProductAsync(inspector, ct);
        var untouched = await SeedProductAsync(inspector, ct);
        var firstBefore = await ReadAsync(client, first.Id, ct);
        var secondBefore = await ReadAsync(client, second.Id, ct);
        var untouchedBefore = await ReadAsync(client, untouched.Id, ct);
        var originalVersion = await VersionAsync(inspector, first.Id, ct);
        BatchItem[] input =
        [
            new(second.Id, secondBefore.Tag, second.Name, second.Price),
            new(first.Id, firstBefore.Tag, "  New catalogue name  ", 22.50m)
        ];

        using var response = await SendBulkAsync(client, input, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = Assert.IsType<BatchResult>(await response.Content.ReadFromJsonAsync<BatchResult>(ct));
        var firstAfter = await ReadAsync(client, first.Id, ct);
        var secondAfter = await ReadAsync(client, second.Id, ct);
        Assert.Equal([new BatchResultItem(second.Id, secondAfter.Tag), new BatchResultItem(first.Id, firstAfter.Tag)], result.Updates);
        Assert.NotEqual(firstBefore.Tag, firstAfter.Tag);
        Assert.NotEqual(secondBefore.Tag, secondAfter.Tag);
        Assert.Equal(new Product(first.Id, "New catalogue name", 22.50m), firstAfter.Product);
        Assert.Equal(second, secondAfter.Product);
        Assert.Equal(untouchedBefore, await ReadAsync(client, untouched.Id, ct));
        var events = await ReadOutboxAsync(inspector, ct);
        Assert.Collection(events,
            entry => Assert.Equal((first.Id, originalVersion + 1, "New catalogue name", 22.50m),
                (entry.ProductId, entry.ProductVersion, entry.Name, entry.Price)),
            entry => Assert.Equal((second.Id, originalVersion + 1, second.Name, second.Price),
                (entry.ProductId, entry.ProductVersion, entry.Name, entry.Price)));
        Assert.All(events, entry => Assert.NotEqual(Guid.Empty, entry.EventId));
        Assert.NotEqual(events[0].EventId, events[1].EventId);

        using var replay = await SendBulkAsync(client, input, ct);
        await AssertTargetProblemAsync(replay, HttpStatusCode.PreconditionFailed, 0, second.Id, ct);
        Assert.Equal(firstAfter, await ReadAsync(client, first.Id, ct));
        Assert.Equal(secondAfter, await ReadAsync(client, second.Id, ct));
        Assert.Equal(events.Select(entry => entry.EventId),
            (await ReadOutboxAsync(inspector, ct)).Select(entry => entry.EventId));
    }

    private static Task<HttpResponseMessage> SendBulkAsync(HttpClient client, BatchItem[] updates, CancellationToken ct) =>
        client.PutAsJsonAsync(BulkPath, new { updates }, ct);

    private static async Task AssertTargetProblemAsync(HttpResponseMessage response, HttpStatusCode status,
        int index, int productId, CancellationToken ct)
    {
        Assert.Equal(status, response.StatusCode);
        using var details = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        Assert.Equal(index, details.RootElement.GetProperty("index").GetInt32());
        Assert.Equal(productId, details.RootElement.GetProperty("productId").GetInt32());
        var cause = status == HttpStatusCode.NotFound ? "does not exist" : "version is stale";
        Assert.Contains(cause, details.RootElement.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    private sealed record BatchItem(int Id, string ExpectedVersion, string Name, decimal Price);
    private sealed record BatchResult(BatchResultItem[] Updates);
    private sealed record BatchResultItem(int Id, string Version);
}
