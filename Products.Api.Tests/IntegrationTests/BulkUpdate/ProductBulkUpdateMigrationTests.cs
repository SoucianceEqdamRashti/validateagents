using System.Net;
using Npgsql;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductBulkUpdateTests
{
    [Fact]
    [Trait("Obligation", "PROD-07-COMPATIBILITY")]
    public async Task Outbox_schema_upgrade_preserves_pending_and_published_events_and_accepts_a_new_bulk_event()
    {
        var ct = TestContext.Current.CancellationToken;
        // Reverse the newest additive migration on the empty schema to seed the immediate predecessor.
        await using (var initializer = CreateFactory())
        using (var bootstrap = CreateAuthenticatedClient(initializer))
        using (var ready = await bootstrap.GetAsync("/health", ct))
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        await using var inspector = await OpenDatabaseAsync(ct);
        await ExecuteAsync(inspector,
            """
            ALTER TABLE "ProductUpdateOutbox" DROP COLUMN "RequestTraceParent";
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%AddProductUpdateRequestTrace';
            INSERT INTO "Products" ("Name", "Price", "Version") VALUES ('Legacy product', 18, 7);
            INSERT INTO "ProductUpdateOutbox"
                ("EventId", "ProductId", "ProductVersion", "Name", "Price", "AttemptCount", "PublishedAt")
            VALUES
                (gen_random_uuid(), 1, 6, 'Older legacy product', 21, 1, statement_timestamp()),
                (gen_random_uuid(), 1, 7, 'Legacy product', 18, 3, NULL);
            """, ct);
        var history = await ReadOutboxAsync(inspector, ct);
        Assert.Equal(2, history.Count);
        Assert.NotNull(history[0].PublishedAt);
        Assert.Null(history[1].PublishedAt);

        await using var upgraded = CreateFactory();
        using var client = CreateAuthenticatedClient(upgraded);
        var legacy = await ReadAsync(client, 1, ct);
        Assert.Equal(new Product(1, "Legacy product", 18m), legacy.Product);
        Assert.Equal<OutboxRow>(history, await ReadOutboxAsync(inspector, ct));
        await using (var oldTraces = new NpgsqlCommand(
            """SELECT count(*) FROM "ProductUpdateOutbox" WHERE "RequestTraceParent" IS NULL""", inspector))
            Assert.Equal(2L, Assert.IsType<long>(await oldTraces.ExecuteScalarAsync(ct)));

        using var response = await SendBulkAsync(client, [new(1, legacy.Tag, "Updated legacy product", 22m)], ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = await ReadOutboxAsync(inspector, ct);
        Assert.Equal<OutboxRow>(history, events.Take(2));
        var added = Assert.Single(events.Skip(2));
        Assert.Equal((1, 8L, "Updated legacy product", 22m), (added.ProductId, added.ProductVersion, added.Name, added.Price));
        Assert.DoesNotContain(history, row => row.EventId == added.EventId);
        await using var newTrace = new NpgsqlCommand(
            """SELECT "RequestTraceParent" FROM "ProductUpdateOutbox" WHERE "EventId" = $1""", inspector);
        newTrace.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = added.EventId });
        Assert.Matches("^00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$",
            Assert.IsType<string>(await newTrace.ExecuteScalarAsync(ct)));
    }
}
