using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Xunit;
using static Products.Api.Tests.IntegrationTests.Approval.ApprovalTestConfiguration;

namespace Products.Api.Tests.IntegrationTests.Approval;

public sealed partial class ProductApprovalTests
{
    [Theory]
    [InlineData("approve", "reject", HttpStatusCode.OK, HttpStatusCode.Conflict, "approved")]
    [InlineData("reject", "approve", HttpStatusCode.OK, HttpStatusCode.Conflict, "rejected")]
    [InlineData("approve", "approve", HttpStatusCode.OK, HttpStatusCode.Conflict, "approved")]
    [InlineData("approve", "update", HttpStatusCode.OK, HttpStatusCode.PreconditionFailed, "approved")]
    [InlineData("approve", "revise", HttpStatusCode.OK, HttpStatusCode.Conflict, "approved")]
    [InlineData("revise", "approve", HttpStatusCode.Accepted, HttpStatusCode.Conflict, "superseded")]
    [InlineData("delete", "approve", HttpStatusCode.NoContent, HttpStatusCode.Conflict, "deleted")]
    [InlineData("approve", "delete", HttpStatusCode.OK, HttpStatusCode.PreconditionFailed, "approved")]
    [Trait("Obligation", "PROD-08-CONFLICT")]
    [Trait("Obligation", "PROD-08-ATOMIC")]
    [Trait("Obligation", "PROD-08-VISIBILITY")]
    public async Task Given_conflicting_requests_When_the_first_holds_the_product_lock_Then_only_its_effects_commit(
        string firstAction, string secondAction, HttpStatusCode firstStatus, HttpStatusCode secondStatus, string finalStatus)
    {
        var testToken = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        var before = await CreateImmediateAsync(maker, "Old lamp", 10m, testToken);
        var pending = await SubmitReplacementAsync(maker, before, "Review New lamp", 20m, testToken);
        await using var inspector = await OpenDatabaseAsync(testToken);
        var trigger = firstAction switch
        {
            "approve" => "AFTER INSERT ON \"ProductUpdateOutbox\"",
            "reject" => "AFTER UPDATE ON \"ProductApprovalSubmissions\"",
            "revise" => "AFTER INSERT ON \"ProductApprovalSubmissions\"",
            "delete" => "AFTER DELETE ON \"Products\"",
            _ => throw new ArgumentOutOfRangeException(nameof(firstAction))
        };
        const int gate = 5123080;
        await ExecuteAsync(inspector,
            $$"""
            CREATE FUNCTION park_approval_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock({{gate}});
                RETURN NULL;
            END;
            $$;
            CREATE TRIGGER park_approval_write {{trigger}}
                FOR EACH ROW EXECUTE FUNCTION park_approval_write();
            """, testToken);

        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = watchdog.Token;
        await using var locker = await OpenDatabaseAsync(ct);
        await using var lockTransaction = await locker.BeginTransactionAsync(ct);
        await ExecuteAsync(locker, $"SELECT pg_advisory_xact_lock({gate})", ct);
        var first = InvokeAsync(firstAction, maker, reviewer, before, pending, ct);
        Task<HttpStatusCode>? second = null;
        try
        {
            await WaitForBlockedRequestsAsync(inspector, ct, first);
            second = InvokeAsync(secondAction, maker, reviewer, before, pending, ct);
            await WaitForBlockedRequestsAsync(inspector, ct, first, second);

            AssertStatus("pending", await ReadSubmissionAsync(reviewer, pending, ct));
            Assert.Equal(before, await ReadProductAsync(maker, before.Value.Id, ct));
            Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));

            await lockTransaction.RollbackAsync(ct);
            Assert.Equal(firstStatus, await first);
            Assert.Equal(secondStatus, await second);
            AssertStatus(finalStatus, await ReadSubmissionAsync(reviewer, pending, ct));
            var events = await ProductOutboxRows.ReadOutboxAsync(inspector, ct);
            if (firstAction == "approve")
            {
                var after = await ReadProductAsync(maker, before.Value.Id, ct);
                Assert.Equal(new Product(before.Value.Id, "Review New lamp", 20m), after.Value);
                Assert.NotEqual(before.Tag, after.Tag);
                var entry = Assert.Single(events);
                Assert.Equal((after.Value.Id, after.Value.Name, after.Value.Price), (entry.ProductId, entry.Name, entry.Price));
            }
            else
            {
                Assert.Empty(events);
                if (firstAction == "delete")
                {
                    using var response = await maker.GetAsync(ProductPath(before.Value.Id), ct);
                    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                }
                else
                {
                    Assert.Equal(before, await ReadProductAsync(maker, before.Value.Id, ct));
                }
            }
        }
        finally
        {
            await watchdog.CancelAsync();
            await lockTransaction.DisposeAsync();
            await DrainRequestsAsync(first, second);
        }
    }

    [Fact]
    [Trait("Obligation", "PROD-08-ELIGIBILITY")]
    [Trait("Obligation", "PROD-08-CONFLICT")]
    public async Task Given_newly_covered_staging_holds_the_product_lock_When_an_ordinary_PUT_uses_the_old_snapshot_Then_it_cannot_bypass_approval()
    {
        var testToken = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var legacy = CreateAuthenticatedClient(factory);
        var before = await CreateImmediateAsync(legacy, "Old lamp", 10m, testToken);
        await using var inspector = await OpenDatabaseAsync(testToken);
        const int gate = 5123081;
        await ExecuteAsync(inspector,
            $$"""
            CREATE FUNCTION park_product_enrollment() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock({{gate}});
                RETURN NULL;
            END;
            $$;
            CREATE TRIGGER park_product_enrollment AFTER UPDATE ON "Products"
                FOR EACH ROW WHEN (OLD."LatestApprovalId" IS NULL AND NEW."LatestApprovalId" IS NOT NULL)
                EXECUTE FUNCTION park_product_enrollment();
            """, testToken);

        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = watchdog.Token;
        await using var locker = await OpenDatabaseAsync(ct);
        await using var lockTransaction = await locker.BeginTransactionAsync(ct);
        await ExecuteAsync(locker, $"SELECT pg_advisory_xact_lock({gate})", ct);
        var staging = SubmitReplacementAsync(maker, before, "Review New lamp", 20m, ct);
        Task<HttpStatusCode>? bypass = null;
        try
        {
            await WaitForBlockedRequestsAsync(inspector, ct, staging);
            bypass = UpdateOrdinaryAsync(legacy, before, ct);
            await WaitForBlockedRequestsAsync(inspector, ct, staging, bypass);
            Assert.Equal(before, await ReadProductAsync(legacy, before.Value.Id, ct));
            Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));

            await lockTransaction.RollbackAsync(ct);
            Assert.Equal(HttpStatusCode.PreconditionFailed, await bypass);
            var pending = await staging;
            AssertStatus("pending", await ReadSubmissionAsync(maker, pending, ct));
            Assert.Equal(before, await ReadProductAsync(legacy, before.Value.Id, ct));
            Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
        }
        finally
        {
            await watchdog.CancelAsync();
            await lockTransaction.DisposeAsync();
            await DrainRequestsAsync(staging, bypass);
        }
    }

    private static async Task<HttpStatusCode> UpdateOrdinaryAsync(HttpClient client, ActiveProduct before, CancellationToken ct)
    {
        using var response = await SendReplacementAsync(client, before, "Unreviewed lamp", 30m, ct);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> InvokeAsync(string action, HttpClient maker, HttpClient reviewer,
        ActiveProduct before, Submission pending, CancellationToken ct)
    {
        using var response = action switch
        {
            "approve" => await reviewer.PostAsync(pending.Path + "/approve", content: null, ct),
            "reject" => await reviewer.PostAsJsonAsync(pending.Path + "/reject", new { reason = "Unconfirmed source" }, ct),
            "revise" => await maker.PostAsJsonAsync(pending.Path + "/revisions", new { name = "Unreviewed lamp", price = 30m }, ct),
            "update" => await SendReplacementAsync(maker, before, "Unreviewed lamp", 30m, ct),
            "delete" => await DeleteAsync(maker, before, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> DeleteAsync(HttpClient client, ActiveProduct product, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, ProductPath(product.Value.Id));
        request.Headers.IfMatch.ParseAdd(product.Tag);
        return await client.SendAsync(request, ct);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task WaitForBlockedRequestsAsync(NpgsqlConnection connection, CancellationToken ct, params Task[] requests)
    {
        // Each case has a private database. The inspector and advisory-lock holder never wait for a lock.
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
            """, connection);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (Assert.IsType<long>(await command.ExecuteScalarAsync(ct)) != requests.Length)
        {
            Assert.All(requests, request => Assert.False(request.IsCompleted, "A competing write finished before its lock wait."));
            await timer.WaitForNextTickAsync(ct);
        }
    }

    private static async Task DrainRequestsAsync(Task first, Task? second)
    {
        try
        {
            await Task.WhenAll(first, second ?? Task.CompletedTask);
        }
        catch (OperationCanceledException)
        {
            // The watchdog released a write after an assertion failed.
        }
    }
}
