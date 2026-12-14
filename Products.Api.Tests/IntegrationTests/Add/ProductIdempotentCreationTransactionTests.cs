using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductIdempotentCreationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Trait("Obligation", "PROD-09-COMMIT")]
    [Trait("Obligation", "PROD-09-REPLAY")]
    [Trait("Obligation", "PROD-09-CONFLICT")]
    [Trait("Obligation", "PROD-09-RECOVERY")]
    public async Task Given_two_hosts_When_the_same_key_is_contested_Then_the_committed_receipt_determines_the_outcome(
        bool differentPayload, bool abortFirst)
    {
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        watchdog.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = watchdog.Token;
        using var logs = new ProductOperationLogObserver();
        await using var firstHost = CreateFactory([Digest(ApiKey)], logs.Configure);
        await using var secondHost = CreateFactory([Digest(ApiKey)], logs.Configure);
        using var firstClient = CreateAuthenticatedClient(firstHost);
        using var secondClient = CreateAuthenticatedClient(secondHost);
        await using var inspector = await OpenDatabaseAsync(ct);
        await using var gate = await OpenDatabaseAsync(ct);
        await using var lockTransaction = await gate.BeginTransactionAsync(ct);
        await ExecuteAsync(inspector,
            $$"""
            CREATE FUNCTION park_product_creation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(5123091);
                {{(abortFirst ? "RAISE EXCEPTION 'synthetic product creation failure';" : "")}}
                RETURN NEW;
            END;
            $$;
            CREATE CONSTRAINT TRIGGER park_product_creation
                AFTER INSERT ON "ProductCreationReceipts" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW WHEN (NEW."Name" = 'First lamp') EXECUTE FUNCTION park_product_creation();
            """, ct);
        await ExecuteAsync(gate, "SELECT pg_advisory_xact_lock(5123091)", ct);
        var key = Guid.NewGuid().ToString();
        const string firstName = "First lamp";
        var secondName = differentPayload ? "Other lamp" : firstName;
        var first = SendCreateAsync(firstClient, firstName, 19m, ct, key);
        Task<HttpResponseMessage>? second = null;
        try
        {
            await WaitForBlockedSessionsAsync(inspector, ct, first);
            second = SendCreateAsync(secondClient, secondName, 19m, ct, key);
            await WaitForBlockedSessionsAsync(inspector, ct, first, second);
            Assert.Equal((0L, 0L, 0L), await ReadCountsAsync(inspector, ct));
            Assert.DoesNotContain(logs.Snapshot, log => log.Name == "ProductCreated");
            await lockTransaction.RollbackAsync(ct);

            var firstResult = await first;
            var secondResult = await second;
            Assert.Equal(abortFirst ? HttpStatusCode.InternalServerError : HttpStatusCode.Created, firstResult.StatusCode);
            Assert.Equal(differentPayload && !abortFirst ? HttpStatusCode.Conflict : HttpStatusCode.Created,
                secondResult.StatusCode);
            var committed = abortFirst ? secondResult : firstResult;
            var product = await ReadProductAsync(committed, ct);
            Assert.Equal(abortFirst ? secondName : firstName, product.Name);
            Assert.Equal(19m, product.Price);
            Assert.Equal(product, await secondClient.GetFromJsonAsync<Product>(committed.Headers.Location, ct));
            if (!differentPayload)
            {
                Assert.Equal(product, await ReadProductAsync(secondResult, ct));
                Assert.Equal(committed.Headers.Location, secondResult.Headers.Location);
            }

            Assert.Equal((1L, 1L, 0L), await ReadCountsAsync(inspector, ct));
            var success = Assert.Single(logs.Snapshot, log => log.Name == "ProductCreated");
            Assert.Equal(product.Id, Assert.IsType<int>(success.Fields["ProductId"]));
        }
        finally
        {
            await watchdog.CancelAsync();
            await lockTransaction.DisposeAsync();
            await DisposeResponseAsync(first);
            await DisposeResponseAsync(second);
        }
    }

    [Fact]
    [Trait("Obligation", "PROD-09-RECOVERY")]
    public async Task Given_a_deferred_write_failure_When_creation_aborts_Then_both_writes_roll_back_and_retry_succeeds()
    {
        var ct = TestContext.Current.CancellationToken;
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], logs.Configure);
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        await ExecuteAsync(inspector,
            """
            CREATE SEQUENCE product_creation_staged;
            CREATE FUNCTION fail_staged_product_creation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM "Products" WHERE "Id" = NEW."ProductId"
                    AND "Name" = NEW."Name" AND "Price" = NEW."Price") THEN
                    PERFORM nextval('product_creation_staged');
                END IF;
                RAISE EXCEPTION 'synthetic product creation failure';
            END;
            $$;
            CREATE CONSTRAINT TRIGGER fail_staged_product_creation
                AFTER INSERT ON "ProductCreationReceipts" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION fail_staged_product_creation();
            """, ct);
        var key = Guid.NewGuid().ToString();

        using var failed = await SendCreateAsync(client, "Reading Lamp", 19m, ct, key);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("synthetic product creation failure", await failed.Content.ReadAsStringAsync(ct));
        await using var witness = new NpgsqlCommand("SELECT is_called FROM product_creation_staged", inspector);
        Assert.True(Assert.IsType<bool>(await witness.ExecuteScalarAsync(ct)));
        Assert.Equal((0L, 0L, 0L), await ReadCountsAsync(inspector, ct));
        Assert.DoesNotContain(logs.Snapshot, log => log.Name == "ProductCreated");

        await ExecuteAsync(inspector, """DROP TRIGGER fail_staged_product_creation ON "ProductCreationReceipts" """, ct);
        using var retry = await SendCreateAsync(client, "Reading Lamp", 19m, ct, key);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal((1L, 1L, 0L), await ReadCountsAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-COMPATIBILITY")]
    public async Task Given_the_previous_schema_When_migrated_Then_historical_products_and_outbox_rows_survive()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var initializer = CreateFactory())
        using (var bootstrap = CreateAuthenticatedClient(initializer))
        using (var ready = await bootstrap.GetAsync("/health", ct))
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        await using var inspector = await OpenDatabaseAsync(ct);
        // Reverse the newly applied additive migration on the empty schema before seeding history.
        await ExecuteAsync(inspector,
            """
            DROP TABLE "ProductCreationReceipts";
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%AddProductCreationReceipts';
            INSERT INTO "Products" ("Name", "Price", "Version") VALUES ('Historical product', 18, 7);
            INSERT INTO "ProductUpdateOutbox"
                ("EventId", "ProductId", "ProductVersion", "Name", "Price", "AttemptCount", "PublishedAt")
            VALUES
                (gen_random_uuid(), 1, 6, 'Older product', 21, 1, statement_timestamp()),
                (gen_random_uuid(), 1, 7, 'Historical product', 18, 3, NULL);
            """, ct);
        var historicalEvents = await ReadOutboxAsync(inspector, ct);
        Assert.Equal(2, historicalEvents.Count);

        await using var upgraded = CreateFactory();
        using var client = CreateAuthenticatedClient(upgraded);
        using var historicalRead = await client.GetAsync("/api/products/1", ct);
        Assert.Equal(HttpStatusCode.OK, historicalRead.StatusCode);
        Assert.Equal(new Product(1, "Historical product", 18m), await ReadProductAsync(historicalRead, ct));
        Assert.Equal("\"product-1-7\"", historicalRead.Headers.ETag?.ToString());
        using var keyed = await SendCreateAsync(client, "Keyed product", 19m, ct, Guid.NewGuid().ToString());
        using var unkeyed = await SendCreateAsync(client, "Unkeyed product", 20m, ct);
        Assert.Equal(HttpStatusCode.Created, keyed.StatusCode);
        Assert.Equal(HttpStatusCode.Created, unkeyed.StatusCode);
        Assert.Equal<OutboxRow>(historicalEvents, await ReadOutboxAsync(inspector, ct));
        Assert.Equal((3L, 1L, 0L), await ReadCountsAsync(inspector, ct));
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task WaitForBlockedSessionsAsync(NpgsqlConnection connection, CancellationToken ct,
        params Task<HttpResponseMessage>[] requests)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
                AND wait_event IN ('advisory', 'transactionid')
            """, connection);
        using var ticks = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (Assert.IsType<long>(await command.ExecuteScalarAsync(ct)) < requests.Length)
        {
            Assert.All(requests, request => Assert.False(request.IsCompleted,
                "A request completed before reaching its expected database wait."));
            await ticks.WaitForNextTickAsync(ct);
        }
    }

    private static async Task DisposeResponseAsync(Task<HttpResponseMessage>? pending)
    {
        if (pending is null)
        {
            return;
        }

        try
        {
            using var response = await pending;
        }
        catch (OperationCanceledException)
        {
            // The watchdog released a request after an assertion failed.
        }
    }
}
