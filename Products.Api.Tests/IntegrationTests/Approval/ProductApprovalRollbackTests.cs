using System.Net;
using Npgsql;
using Xunit;
using static Products.Api.Tests.IntegrationTests.Approval.ApprovalTestConfiguration;

namespace Products.Api.Tests.IntegrationTests.Approval;

public sealed partial class ProductApprovalTests
{
    [Fact]
    [Trait("Obligation", "PROD-08-ATOMIC")]
    public async Task Given_an_exhausted_active_version_When_approval_cannot_advance_it_Then_nothing_commits()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = ApprovalFactory();
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        var product = await CreateImmediateAsync(maker, "Old lamp", 10m, ct);
        await using var inspector = await OpenDatabaseAsync(ct);
        await using (var seed = new NpgsqlCommand("""UPDATE "Products" SET "Version" = $1 WHERE "Id" = $2""", inspector))
        {
            seed.Parameters.Add(new NpgsqlParameter<long> { TypedValue = long.MaxValue });
            seed.Parameters.Add(new NpgsqlParameter<int> { TypedValue = product.Value.Id });
            Assert.Equal(1, await seed.ExecuteNonQueryAsync(ct));
        }
        var before = await ReadProductAsync(maker, product.Value.Id, ct);
        var pending = await SubmitReplacementAsync(maker, before, "Review New lamp", 20m, ct);

        using var approval = await reviewer.PostAsync(pending.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.InternalServerError, approval.StatusCode);
        AssertStatus("pending", await ReadSubmissionAsync(reviewer, pending, ct));
        Assert.Equal(before, await ReadProductAsync(maker, product.Value.Id, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-08-ATOMIC")]
    [Trait("Obligation", "PROD-08-AUDIT")]
    public async Task Given_a_deferred_outbox_failure_When_approval_cannot_commit_Then_all_effects_roll_back_and_retry_succeeds()
    {
        var ct = TestContext.Current.CancellationToken;
        using var logs = new ProductOperationLogObserver();
        await using var factory = ApprovalFactory(configureLogging: logs.Configure);
        using var maker = Client(factory, submitterKey);
        using var reviewer = Client(factory, approverKey);
        var before = await CreateImmediateAsync(maker, "Old lamp", 10m, ct);
        var pending = await SubmitReplacementAsync(maker, before, "Review New lamp", 20m, ct);
        await using var inspector = await OpenDatabaseAsync(ct);
        await ExecuteAsync(inspector,
            """
            CREATE SEQUENCE approval_test_staged;
            CREATE FUNCTION fail_staged_approval() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "Products" WHERE "Id" = NEW."ProductId"
                    AND "Name" = NEW."Name" AND "Version" = NEW."ProductVersion")
                    AND EXISTS (SELECT 1 FROM "ProductApprovalSubmissions"
                        WHERE "ProductId" = NEW."ProductId" AND "Status" = 'Approved'
                            AND "DecidedBy" IS NOT NULL AND "DecidedAt" IS NOT NULL) THEN
                    PERFORM nextval('approval_test_staged');
                END IF;
                RAISE EXCEPTION 'synthetic approval commit failure';
            END;
            $$;
            CREATE CONSTRAINT TRIGGER fail_staged_approval
                AFTER INSERT ON "ProductUpdateOutbox" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION fail_staged_approval();
            """, ct);

        using var failed = await reviewer.PostAsync(pending.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("synthetic approval commit failure", await failed.Content.ReadAsStringAsync(ct));
        await using var witness = new NpgsqlCommand("SELECT is_called FROM approval_test_staged", inspector);
        Assert.True(Assert.IsType<bool>(await witness.ExecuteScalarAsync(ct)));
        AssertStatus("pending", await ReadSubmissionAsync(reviewer, pending, ct));
        Assert.Equal(before, await ReadProductAsync(maker, before.Value.Id, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
        Assert.DoesNotContain(logs.Snapshot, log => log.Name == "ProductApprovalDecided");

        await ExecuteAsync(inspector, """DROP TRIGGER fail_staged_approval ON "ProductUpdateOutbox" """, ct);
        using var retried = await reviewer.PostAsync(pending.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        var after = await ReadProductAsync(maker, before.Value.Id, ct);
        Assert.Equal(new Product(before.Value.Id, "Review New lamp", 20m), after.Value);
        Assert.NotEqual(before.Tag, after.Tag);
        AssertStatus("approved", await ReadSubmissionAsync(maker, pending, ct));
        Assert.Single(await ProductOutboxRows.ReadOutboxAsync(inspector, ct));
    }
}
