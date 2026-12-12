using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Products.Api.Tests.IntegrationTests.Approval.ApprovalTestConfiguration;

namespace Products.Api.Tests.IntegrationTests.Approval;

public sealed partial class ProductApprovalTests : ProductEndpointTest
{
    private const string Products = "/api/products";
    private readonly string submitterKey = NewKey();
    private readonly string approverKey = NewKey();

    [Fact]
    [Trait("Obligation", "PROD-08-ELIGIBILITY")]
    [Trait("Obligation", "PROD-08-SUBMIT")]
    [Trait("Obligation", "PROD-08-VISIBILITY")]
    [Trait("Obligation", "PROD-08-ATOMIC")]
    [Trait("Obligation", "PROD-02-HEAD-NOTFOUND")]
    public async Task Given_covered_creation_When_approved_Then_only_reviewed_data_becomes_visible_and_one_event_commits()
    {
        var ct = TestContext.Current.CancellationToken;
        const string traceId = "090a4bcdd3214bbcaaee7cd16b53c730";
        using var logs = new ProductOperationLogObserver();
        await using var factory = ApprovalFactory(configureLogging: logs.Configure);
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        using var consumer = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, Products)
        {
            Content = JsonContent.Create(new { name = "Review New lamp", price = 10.25m })
        };
        request.Headers.Add("traceparent", $"00-{traceId}-b0854bb4ed3d31b8-01");
        using var accepted = await maker.SendAsync(request, ct);
        var submission = await ReadAcceptedAsync(accepted, ct);
        var submissionLog = Assert.Single(logs.Snapshot, log => log.Name == "ProductApprovalSubmitted");
        Assert.Equal(submission.ProductId, Assert.IsType<int>(submissionLog.Fields["ProductId"]));
        Assert.Equal(Guid.Parse(submission.Id), Assert.IsType<Guid>(submissionLog.Fields["SubmissionId"]));
        Assert.Equal(traceId, Assert.IsType<string>(submissionLog.Fields["TraceId"]));
        Assert.Equal(traceId, submissionLog.Context.TraceId.ToHexString());

        using var hidden = await consumer.GetAsync(ProductPath(submission.ProductId), ct);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var headRequest = new HttpRequestMessage(HttpMethod.Head, ProductPath(submission.ProductId));
        using var hiddenHead = await consumer.SendAsync(headRequest, ct);
        Assert.Equal(HttpStatusCode.NotFound, hiddenHead.StatusCode);
        Assert.Null(hiddenHead.Headers.ETag);
        Assert.Empty(await hiddenHead.Content.ReadAsByteArrayAsync(ct));
        AssertStatus("pending", await ReadSubmissionAsync(reviewer, submission, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));

        using var approval = await reviewer.PostAsync(submission.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        Assert.True(approval.Headers.CacheControl?.NoStore);
        AssertStatus("approved", await ReadSubmissionAsync(maker, submission, ct));

        var active = await ReadProductAsync(consumer, submission.ProductId, ct);
        Assert.Equal(new Product(submission.ProductId, "Review New lamp", 10.25m), active.Value);
        var entry = Assert.Single(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
        Assert.Equal((active.Value.Id, active.Value.Name, active.Value.Price), (entry.ProductId, entry.Name, entry.Price));
        Assert.NotEqual(Guid.Empty, entry.EventId);

        using var replay = await reviewer.PostAsync(submission.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Equal(active, await ReadProductAsync(consumer, submission.ProductId, ct));
        Assert.Equal(entry, Assert.Single(await ProductOutboxRows.ReadOutboxAsync(inspector, ct)));
    }

    private WebApplicationFactory<Program> ApprovalFactory(
        int? coveredProductId = null, bool enablePrefix = true,
        Action<ILoggingBuilder>? configureLogging = null)
        => CreateFactory([Digest(ApiKey)], configureLogging, customize: builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                AddPolicy(configuration, Digest(submitterKey), Digest(approverKey), enablePrefix, coveredProductId)));

    private static string ProductPath(int id) => $"{Products}/{id}";

    private static async Task<Submission> ReadAcceptedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        AssertStatus("pending", data);
        var submission = new Submission(data.GetProperty("productId").GetInt32(), data.GetProperty("submissionId").ToString());
        Assert.True(submission.ProductId > 0);
        Assert.True(Guid.TryParse(submission.Id, out var id));
        Assert.NotEqual(Guid.Empty, id);
        Assert.EndsWith(submission.Path, response.Headers.Location?.OriginalString, StringComparison.Ordinal);
        return submission;
    }

    private static void AssertStatus(string expected, JsonElement response) =>
        Assert.Equal(expected, response.GetProperty("status").GetString());

    private static async Task<JsonElement> ReadSubmissionAsync(HttpClient client, Submission submission, CancellationToken ct)
    {
        using var response = await client.GetAsync(submission.Path, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal(submission.ProductId, data.GetProperty("productId").GetInt32());
        Assert.Equal(submission.Id, data.GetProperty("submissionId").ToString());
        return data;
    }

    private static async Task<ActiveProduct> ReadProductAsync(HttpClient client, int id, CancellationToken ct)
    {
        using var response = await client.GetAsync(ProductPath(id), ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var value = Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(ct));
        var tag = response.Headers.ETag;
        Assert.NotNull(tag);
        Assert.False(tag.IsWeak);
        return new ActiveProduct(value, tag.ToString());
    }

    private async Task<NpgsqlConnection> OpenDatabaseAsync(CancellationToken ct)
    {
        var connection = CreateDatabaseConnection();
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private sealed record Submission(int ProductId, string Id)
    {
        public string Path => $"{ProductPath(ProductId)}/approvals/{Id}";
    }

    private sealed record ActiveProduct(Product Value, string Tag);
}
