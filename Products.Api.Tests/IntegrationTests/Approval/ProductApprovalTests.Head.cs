using System.Net;
using System.Net.Http.Json;
using Xunit;
using static Products.Api.Tests.IntegrationTests.Approval.ApprovalTestConfiguration;

namespace Products.Api.Tests.IntegrationTests.Approval;

public sealed partial class ProductApprovalTests
{
    [Fact]
    [Trait("Obligation", "PROD-02-HEAD-ETAG")]
    [Trait("Obligation", "PROD-02-HEAD-READONLY")]
    [Trait("Obligation", "PROD-02-HEAD-NOEVENT")]
    public async Task Head_tracks_the_committed_version_without_changing_approval_or_outbox()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        await using var inspector = await OpenDatabaseAsync(ct);
        var before = await CreateImmediateAsync(maker, "Old lamp", 10m, ct);
        var pending = await SubmitReplacementAsync(maker, before, "Review New lamp", 12m, ct);

        await AssertHeadAsync(before);
        Assert.Equal(before, await ReadProductAsync(maker, before.Value.Id, ct));
        AssertStatus("pending", await ReadSubmissionAsync(reviewer, pending, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));

        using var approval = await reviewer.PostAsync(pending.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var after = await ReadProductAsync(maker, before.Value.Id, ct);
        Assert.NotEqual(before.Tag, after.Tag);
        await AssertHeadAsync(after);
        Assert.Equal(after, await ReadProductAsync(maker, before.Value.Id, ct));
        AssertStatus("approved", await ReadSubmissionAsync(reviewer, pending, ct));
        var entry = Assert.Single(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
        Assert.Equal((after.Value.Id, after.Value.Name, after.Value.Price), (entry.ProductId, entry.Name, entry.Price));

        async Task AssertHeadAsync(ActiveProduct product)
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, ProductPath(product.Value.Id));
            using var response = await maker.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(product.Tag, response.Headers.ETag?.ToString());
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(ct));
        }
    }

    [Fact]
    [Trait("Obligation", "PROD-02-HEAD-NOTFOUND")]
    public async Task Head_hides_a_product_that_is_pending_its_first_approval()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var consumer = CreateAuthenticatedClient(factory);
        using var proposed = await maker.PostAsJsonAsync(Products, new { name = "Review New lamp", price = 10.25m }, ct);
        var submission = await ReadAcceptedAsync(proposed, ct);

        using var request = new HttpRequestMessage(HttpMethod.Head, ProductPath(submission.ProductId));
        using var response = await consumer.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(response.Headers.ETag);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(ct));
    }
}
