using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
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
    [Trait("Obligation", "PROD-08-STATUS")]
    [Trait("Obligation", "PROD-08-SUBMIT")]
    [Trait("Obligation", "PROD-08-ELIGIBILITY")]
    [Trait("Obligation", "PROD-08-VISIBILITY")]
    [Trait("Obligation", "PROD-08-REJECT")]
    [Trait("Obligation", "PROD-08-REVISE")]
    [Trait("Obligation", "PROD-08-CONFLICT")]
    [Trait("Obligation", "PROD-08-AUDIT")]
    public async Task Given_a_rejected_replacement_When_revised_after_restart_Then_history_and_active_data_are_preserved()
    {
        var ct = TestContext.Current.CancellationToken;
        const string reason = "Supplier documentation did not match";
        ActiveProduct before;
        Submission rejected;
        Submission pending;
        JsonElement originalDecision;
        using var logs = new ProductOperationLogObserver();

        await using (var original = ApprovalFactory(configureLogging: logs.Configure))
        using (var maker = Client(original, submitterKey))
        using (var reviewer = Client(original, approverKey))
        {
            before = await CreateImmediateAsync(maker, "Old lamp", 10m, ct);
            rejected = await SubmitReplacementAsync(maker, before, "Review New lamp", 12m, ct);
            Assert.Equal(before, await ReadProductAsync(maker, before.Value.Id, ct));

            foreach (var invalidReason in new[] { "", "   ", "invalid\0reason", new string('x', 1001) })
            {
                using var invalid = await reviewer.PostAsJsonAsync(rejected.Path + "/reject", new { reason = invalidReason }, ct);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
            AssertStatus("pending", await ReadSubmissionAsync(reviewer, rejected, ct));

            using var rejection = await reviewer.PostAsJsonAsync(rejected.Path + "/reject", new { reason }, ct);
            Assert.Equal(HttpStatusCode.OK, rejection.StatusCode);
            Assert.True(rejection.Headers.CacheControl?.NoStore);
            originalDecision = await ReadSubmissionAsync(maker, rejected, ct);
            AssertStatus("rejected", originalDecision);
            Assert.Equal(reason, originalDecision.GetProperty("rejectionReason").GetString());
            Assert.Equal(Submitter, originalDecision.GetProperty("submittedBy").GetString());
            Assert.Equal(Approver, originalDecision.GetProperty("decidedBy").GetString());
            Assert.True(originalDecision.GetProperty("decidedAt").GetDateTimeOffset() >=
                originalDecision.GetProperty("submittedAt").GetDateTimeOffset());
            Assert.Equal(before, await ReadProductAsync(maker, before.Value.Id, ct));
            var log = Assert.Single(logs.Snapshot, entry => entry.Name == "ProductApprovalDecided");
            Assert.Equal(before.Value.Id, Assert.IsType<int>(log.Fields["ProductId"]));
            Assert.Equal(Guid.Parse(rejected.Id), Assert.IsType<Guid>(log.Fields["SubmissionId"]));
            Assert.Null(log.Fields["EventId"]);
            Assert.Equal(log.Context.TraceId.ToHexString(), Assert.IsType<string>(log.Fields["TraceId"]));
            Assert.NotEqual(default, log.Context.TraceId);
            Assert.All(log.Fields.Values.Select(value => value?.ToString() ?? "").Append(log.Message), entry =>
            {
                Assert.DoesNotContain(reason, entry, StringComparison.Ordinal);
                Assert.DoesNotContain("Review New lamp", entry, StringComparison.Ordinal);
                Assert.DoesNotContain(approverKey, entry, StringComparison.Ordinal);
            });

            pending = await ReviseAsync(maker, rejected, "Revised lamp", 13m, ct);
            Assert.NotEqual(rejected.Id, pending.Id);
        }

        // Persisted coverage applies to future writes even if the restarted host has no matching selector.
        await using var restarted = ApprovalFactory(enablePrefix: false);
        using var restartedMaker = Client(restarted, submitterKey);
        using var restartedReviewer = Client(restarted, approverKey);
        await using var inspector = await OpenDatabaseAsync(ct);
        var recovered = await ReadSubmissionAsync(restartedReviewer, pending, ct);
        AssertStatus("pending", recovered);
        Assert.Equal("Revised lamp", recovered.GetProperty("name").GetString());
        Assert.Equal(13m, recovered.GetProperty("price").GetDecimal());
        Assert.True(JsonElement.DeepEquals(originalDecision, await ReadSubmissionAsync(restartedMaker, rejected, ct)));

        using var stale = await restartedReviewer.PostAsync(rejected.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(before, await ReadProductAsync(restartedMaker, before.Value.Id, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));

        var latest = await SubmitReplacementAsync(restartedMaker, before, "Latest lamp", 14m, ct);
        Assert.NotEqual(pending.Id, latest.Id);
        var superseded = await ReadSubmissionAsync(restartedReviewer, pending, ct);
        AssertStatus("superseded", superseded);
        Assert.Equal("Revised lamp", superseded.GetProperty("name").GetString());
        Assert.Equal(Submitter, superseded.GetProperty("submittedBy").GetString());
        using var stalePending = await restartedReviewer.PostAsync(pending.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.Conflict, stalePending.StatusCode);
        var conflict = await stalePending.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Contains("submission", conflict.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await ReadProductAsync(restartedMaker, before.Value.Id, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));

        using var approval = await restartedReviewer.PostAsync(latest.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var after = await ReadProductAsync(restartedMaker, before.Value.Id, ct);
        Assert.NotEqual(before.Tag, after.Tag);
        Assert.Equal(new Product(before.Value.Id, "Latest lamp", 14m), after.Value);
        var entry = Assert.Single(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
        Assert.Equal((after.Value.Id, after.Value.Name, after.Value.Price), (entry.ProductId, entry.Name, entry.Price));
    }

    [Theory]
    [InlineData("product-id", false)]
    [InlineData("active-name", true)]
    [InlineData("proposed-name", false)]
    [InlineData("persisted", true)]
    [Trait("Obligation", "PROD-08-BULK")]
    [Trait("Obligation", "PROD-08-ELIGIBILITY")]
    public async Task Given_a_mixed_bulk_request_When_one_item_is_covered_Then_no_change_or_event_commits(
        string selector, bool coveredFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        ActiveProduct ordinary;
        ActiveProduct covered;
        await using (var original = ApprovalFactory(enablePrefix: selector == "persisted"))
        using (var maker = Client(original, submitterKey))
        {
            ordinary = await CreateImmediateAsync(maker, "Uncovered lamp", 10m, ct);
            covered = await CreateImmediateAsync(maker, selector == "active-name" ? "Review Old lamp" : "Old lamp", 12m, ct);
            if (selector == "persisted")
            {
                await SubmitReplacementAsync(maker, covered, "Review New lamp", 14m, ct);
            }
        }

        await using var factory = ApprovalFactory(selector == "product-id" ? covered.Value.Id : null,
            enablePrefix: selector is "active-name" or "proposed-name");
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = new { id = ordinary.Value.Id, expectedVersion = ordinary.Tag, name = "Would change", price = 3m };
        var second = new
        {
            id = covered.Value.Id,
            expectedVersion = covered.Tag,
            name = selector == "proposed-name" ? "  rEvIeW Proposed lamp  " : "Covered replacement",
            price = 4m
        };
        var updates = coveredFirst ? new[] { second, first } : [first, second];
        using var response = await client.PutAsJsonAsync(Products + "/bulk", new { updates }, ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var failure = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Contains("individual approval", failure.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ordinary, await ReadProductAsync(client, ordinary.Value.Id, ct));
        Assert.Equal(covered, await ReadProductAsync(client, covered.Value.Id, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-08-CONFLICT")]
    [Trait("Obligation", "PROD-08-AUDIT")]
    public async Task Given_a_pending_replacement_When_product_is_deleted_Then_the_submission_cannot_activate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        await using var inspector = await OpenDatabaseAsync(ct);
        var active = await CreateImmediateAsync(maker, "Existing lamp", 10m, ct);
        var pending = await SubmitReplacementAsync(maker, active, "Review New lamp", 20m, ct);
        using var deletion = new HttpRequestMessage(HttpMethod.Delete, ProductPath(active.Value.Id));
        deletion.Headers.IfMatch.ParseAdd(active.Tag);
        using var deleted = await maker.SendAsync(deletion, ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var approval = await reviewer.PostAsync(pending.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.Conflict, approval.StatusCode);
        using var rejection = await reviewer.PostAsJsonAsync(pending.Path + "/reject", new { reason = "Deleted" }, ct);
        Assert.Equal(HttpStatusCode.Conflict, rejection.StatusCode);
        AssertStatus("deleted", await ReadSubmissionAsync(maker, pending, ct));
        using var missing = await maker.GetAsync(ProductPath(active.Value.Id), ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
        await using var count = new NpgsqlCommand("""SELECT COUNT(*) FROM "ProductDeletionOutbox" """, inspector);
        Assert.Equal(1L, Assert.IsType<long>(await count.ExecuteScalarAsync(ct)));
    }

    private static async Task<ActiveProduct> CreateImmediateAsync(HttpClient client, string name, decimal price, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync(Products, new { name, price }, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var value = Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(ct));
        return await ReadProductAsync(client, value.Id, ct);
    }

    private static async Task<Submission> SubmitReplacementAsync(
        HttpClient client, ActiveProduct product, string name, decimal price, CancellationToken ct)
    {
        using var response = await SendReplacementAsync(client, product, name, price, ct);
        return await ReadAcceptedAsync(response, ct);
    }

    private static async Task<HttpResponseMessage> SendReplacementAsync(
        HttpClient client, ActiveProduct product, string name, decimal price, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, ProductPath(product.Value.Id))
        {
            Content = JsonContent.Create(new { name, price })
        };
        request.Headers.IfMatch.ParseAdd(product.Tag);
        return await client.SendAsync(request, ct);
    }

    private static async Task<Submission> ReviseAsync(
        HttpClient client, Submission submission, string name, decimal price, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync(submission.Path + "/revisions", new { name, price }, ct);
        var revision = await ReadAcceptedAsync(response, ct);
        Assert.Equal(submission.ProductId, revision.ProductId);
        return revision;
    }
}
