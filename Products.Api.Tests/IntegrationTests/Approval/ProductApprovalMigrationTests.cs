using System.Net;
using Npgsql;
using Xunit;
using static Products.Api.Tests.IntegrationTests.Approval.ApprovalTestConfiguration;
using static ProductOutboxRows;

namespace Products.Api.Tests.IntegrationTests.Approval;

public sealed partial class ProductApprovalTests
{
    [Fact]
    [Trait("Obligation", "PROD-08-ELIGIBILITY")]
    [Trait("Obligation", "PROD-08-PUBLICATION")]
    public async Task Given_the_previous_schema_When_upgraded_Then_existing_product_and_outbox_history_survive()
    {
        var ct = TestContext.Current.CancellationToken;
        // Establish the exact preceding schema on an empty database before inserting historical rows.
        await using (var initializer = CreateFactory())
        using (var bootstrap = CreateAuthenticatedClient(initializer))
        using (var ready = await bootstrap.GetAsync("/health", ct))
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        await using var inspector = await OpenDatabaseAsync(ct);
        await using (var seed = new NpgsqlCommand(
            """
            DROP TABLE "ProductApprovalSubmissions";
            ALTER TABLE "Products" DROP COLUMN "LatestApprovalId", DROP COLUMN "IsPendingCreation";
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%AddProductApprovalWorkflow';
            INSERT INTO "Products" ("Name", "Price", "Version") VALUES ('Historical product', 18, 7);
            INSERT INTO "ProductUpdateOutbox"
                ("EventId", "ProductId", "ProductVersion", "Name", "Price", "AttemptCount", "PublishedAt")
            VALUES
                (gen_random_uuid(), 1, 6, 'Older product', 21, 1, statement_timestamp()),
                (gen_random_uuid(), 1, 7, 'Historical product', 18, 3, NULL);
            """, inspector))
            await seed.ExecuteNonQueryAsync(ct);

        var history = await ReadOutboxAsync(inspector, ct);
        Assert.Equal(2, history.Count);
        await using var upgraded = ApprovalFactory(coveredProductId: 1);
        using var maker = Client(upgraded, submitterKey);
        using var approver = Client(upgraded, approverKey);
        var active = await ReadProductAsync(maker, 1, ct);
        Assert.Equal(new Product(1, "Historical product", 18m), active.Value);
        Assert.Equal<OutboxRow>(history, await ReadOutboxAsync(inspector, ct));

        Assert.Equal("\"product-1-7\"", active.Tag);
        var submission = await SubmitReplacementAsync(maker, active, "Updated after migration", 23m, ct);
        Assert.Equal(active, await ReadProductAsync(maker, 1, ct));
        using var decision = await approver.PostAsync(submission.Path + "/approve", content: null, ct);
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        var events = await ReadOutboxAsync(inspector, ct);
        Assert.Equal<OutboxRow>(history, events.Take(2));
        var approved = Assert.Single(events.Skip(2));
        Assert.Equal((1, 8L, "Updated after migration", 23m),
            (approved.ProductId, approved.ProductVersion, approved.Name, approved.Price));
    }
}
