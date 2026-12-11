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
    [Trait("Obligation", "PROD-08-STATUS")]
    [Trait("Obligation", "PROD-08-CONFLICT")]
    public async Task Given_a_submission_for_another_product_When_referenced_Then_all_operations_return_not_found()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        var first = await CreateImmediateAsync(maker, "First original lamp", 10m, ct);
        var second = await CreateImmediateAsync(maker, "Second original lamp", 20m, ct);
        const string reviewName = "Review Private first proposal";
        var proposal = await SubmitReplacementAsync(maker, first, reviewName, 11m, ct);
        var other = await SubmitReplacementAsync(maker, second, "Review Second proposal", 21m, ct);
        var mismatched = new Submission(other.ProductId, proposal.Id);

        using var status = await reviewer.GetAsync(mismatched.Path, ct);
        using var revision = await maker.PostAsJsonAsync(mismatched.Path + "/revisions",
            new { name = "Revision of unrelated product", price = 3m }, ct);
        using var approval = await reviewer.PostAsync(mismatched.Path + "/approve", content: null, ct);
        using var rejection = await reviewer.PostAsJsonAsync(mismatched.Path + "/reject", new { reason = "Unrelated" }, ct);
        foreach (var response in new[] { status, revision, approval, rejection })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain(reviewName, await response.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        }

        AssertStatus("pending", await ReadSubmissionAsync(maker, proposal, ct));
        AssertStatus("pending", await ReadSubmissionAsync(maker, other, ct));
        Assert.Equal(first, await ReadProductAsync(maker, first.Value.Id, ct));
        Assert.Equal(second, await ReadProductAsync(maker, second.Value.Id, ct));
        await using var inspector = await OpenDatabaseAsync(ct);
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-08-SUBMIT")]
    [Trait("Obligation", "PROD-08-REVISE")]
    [Trait("Obligation", "PROD-08-REJECT")]
    public async Task Given_NUL_in_proposal_or_rejection_input_When_sent_Then_validation_identifies_the_field_safely()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        var active = await CreateImmediateAsync(maker, "Old lamp", 10m, ct);
        var pending = await SubmitReplacementAsync(maker, active, "Review New lamp", 11m, ct);
        const string privateMarker = "synthetic-private-input";
        var invalidName = $"Review {privateMarker}\0";
        using var creation = await maker.PostAsJsonAsync(Products, new { name = invalidName, price = 4m }, ct);
        using var replacement = await SendReplacementAsync(maker, active, invalidName, 4m, ct);
        using var revision = await maker.PostAsJsonAsync(pending.Path + "/revisions", new { name = invalidName, price = 4m }, ct);
        using var rejection = await reviewer.PostAsJsonAsync(pending.Path + "/reject", new { reason = $"{privateMarker}\0" }, ct);
        await AssertSafeValidationAsync(creation, "Name", privateMarker, ct);
        await AssertSafeValidationAsync(replacement, "Name", privateMarker, ct);
        await AssertSafeValidationAsync(revision, "Name", privateMarker, ct);
        await AssertSafeValidationAsync(rejection, "Reason", privateMarker, ct);

        AssertStatus("pending", await ReadSubmissionAsync(maker, pending, ct));
        Assert.Equal(active, await ReadProductAsync(maker, active.Value.Id, ct));
        await using var inspector = await OpenDatabaseAsync(ct);
        await using var counts = new NpgsqlCommand(
            """SELECT (SELECT COUNT(*) FROM "Products"), (SELECT COUNT(*) FROM "ProductApprovalSubmissions")""", inspector);
        await using (var rows = await counts.ExecuteReaderAsync(ct))
        {
            Assert.True(await rows.ReadAsync(ct));
            Assert.Equal(1L, rows.GetInt64(0));
            Assert.Equal(1L, rows.GetInt64(1));
        }
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-08-STATUS")]
    [Trait("Obligation", "PROD-08-AUTHORIZATION")]
    public async Task OpenApi_documents_approval_operations_and_the_API_key_requirement()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory(configureApiKey: false);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var paths = document.GetProperty("paths");
        const string submission = "/api/products/{id}/approvals/{submissionId}";
        var operations = new[]
        {
            (Path: submission, Method: "get", Id: "GetProductApprovalStatus", SummaryTerm: "status"),
            (Path: submission + "/revisions", Method: "post", Id: "ReviseProductApproval", SummaryTerm: "revision"),
            (Path: submission + "/approve", Method: "post", Id: "ApproveProductSubmission", SummaryTerm: "activate"),
            (Path: submission + "/reject", Method: "post", Id: "RejectProductSubmission", SummaryTerm: "reason")
        };
        foreach (var (path, method, operationId, summaryTerm) in operations)
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            Assert.Equal(operationId, operation.GetProperty("operationId").GetString());
            Assert.Contains(summaryTerm, operation.GetProperty("summary").GetString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(operation.GetProperty("security").EnumerateArray(), entry => entry.TryGetProperty("ApiKey", out _));
        }

        var product = paths.GetProperty("/api/products/{id}");
        foreach (var method in new[] { "put", "delete" })
        {
            var operation = product.GetProperty(method);
            Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
            var parameters = operation.GetProperty("parameters");
            var id = Assert.Single(parameters.EnumerateArray(), option => option.GetProperty("name").GetString() == "id");
            Assert.Equal("path", id.GetProperty("in").GetString());
            var ifMatch = Assert.Single(parameters.EnumerateArray(), option => option.GetProperty("name").GetString() == "If-Match");
            Assert.Equal("header", ifMatch.GetProperty("in").GetString());
            Assert.True(ifMatch.GetProperty("required").GetBoolean());
            Assert.Equal("string", ifMatch.GetProperty("schema").GetProperty("type").GetString());
            Assert.Contains("strong tag", ifMatch.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        var bulk = paths.GetProperty("/api/products/bulk").GetProperty("put");
        Assert.False(string.IsNullOrWhiteSpace(bulk.GetProperty("summary").GetString()));
        Assert.True(bulk.GetProperty("responses").TryGetProperty("409", out _));
    }

    private static async Task AssertSafeValidationAsync(HttpResponseMessage response, string field, string privateMarker,
        CancellationToken ct)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.DoesNotContain(privateMarker, body.GetRawText(), StringComparison.Ordinal);
        var message = Assert.Single(body.GetProperty("errors").GetProperty(field).EnumerateArray()).GetString();
        Assert.Contains("NUL character", message, StringComparison.Ordinal);
    }
}
