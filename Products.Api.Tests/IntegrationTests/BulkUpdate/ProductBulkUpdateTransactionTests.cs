using System.Net;
using Npgsql;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductBulkUpdateTests
{
    [Fact]
    [Trait("Obligation", "PROD-07-ROLLBACK")]
    public async Task Version_overflow_does_not_wrap_or_commit_other_products()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = await SeedProductAsync(inspector, ct);
        var last = await SeedProductAsync(inspector, ct);
        await using (var setVersion = new NpgsqlCommand(
            """UPDATE "Products" SET "Version" = 9223372036854775807 WHERE "Id" = $1""", inspector))
        {
            setVersion.Parameters.Add(new NpgsqlParameter<int> { TypedValue = last.Id });
            Assert.Equal(1, await setVersion.ExecuteNonQueryAsync(ct));
        }

        var firstBefore = await ReadAsync(client, first.Id, ct);
        var lastBefore = await ReadAsync(client, last.Id, ct);
        using var response = await SendBulkAsync(client,
            [new(first.Id, firstBefore.Tag, "Would advance", 1m), new(last.Id, lastBefore.Tag, "Would overflow", 2m)], ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(firstBefore, await ReadAsync(client, first.Id, ct));
        Assert.Equal(lastBefore, await ReadAsync(client, last.Id, ct));
        Assert.Equal(long.MaxValue, await VersionAsync(inspector, last.Id, ct));
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-07-ROLLBACK")]
    public async Task Outbox_failure_after_staged_updates_rolls_back_every_product_and_event()
    {
        var ct = TestContext.Current.CancellationToken;
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], logs.Configure);
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = await SeedProductAsync(inspector, ct);
        var second = await SeedProductAsync(inspector, ct);
        var firstBefore = await ReadAsync(client, first.Id, ct);
        var secondBefore = await ReadAsync(client, second.Id, ct);
        await ExecuteAsync(inspector,
            """
            CREATE SEQUENCE bulk_test_staged;
            CREATE FUNCTION reject_staged_bulk_updates() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF (SELECT count(*) FROM "Products" WHERE "Name" = 'Staged update') = 2
                    AND (SELECT count(*) FROM "ProductUpdateOutbox" WHERE "Name" = 'Staged update') = 2 THEN
                    PERFORM nextval('bulk_test_staged');
                END IF;
                RAISE EXCEPTION 'synthetic database write failure';
            END;
            $$;
            CREATE CONSTRAINT TRIGGER reject_staged_bulk_updates
                AFTER INSERT ON "ProductUpdateOutbox" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION reject_staged_bulk_updates();
            """, ct);

        using var response = await SendBulkAsync(client,
            [new(first.Id, firstBefore.Tag, "Staged update", 30m), new(second.Id, secondBefore.Tag, "Staged update", 31m)], ct);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("synthetic database write failure", await response.Content.ReadAsStringAsync(ct));
        await using var witness = new NpgsqlCommand("SELECT is_called FROM bulk_test_staged", inspector);
        Assert.True(Assert.IsType<bool>(await witness.ExecuteScalarAsync(ct)));
        Assert.Equal(firstBefore, await ReadAsync(client, first.Id, ct));
        Assert.Equal(secondBefore, await ReadAsync(client, second.Id, ct));
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
        Assert.DoesNotContain(logs.Snapshot, log => log.Name is "BulkProductUpdateCommitted" or "ProductUpdateCommitted");
    }

    [Theory]
    [InlineData("update")]
    [InlineData("bulk")]
    [InlineData("delete")]
    [Trait("Obligation", "PROD-07-CONFLICT")]
    [Trait("Obligation", "PROD-07-RESPONSIVENESS")]
    public async Task Bulk_holds_only_target_locks_and_competing_writes_cannot_consume_the_same_version(string operation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = await SeedProductAsync(inspector, ct);
        var second = await SeedProductAsync(inspector, ct);
        var disjoint = await SeedProductAsync(inspector, ct);
        var firstBefore = await ReadAsync(client, first.Id, ct);
        var secondBefore = await ReadAsync(client, second.Id, ct);
        var disjointBefore = await ReadAsync(client, disjoint.Id, ct);
        await ExecuteAsync(inspector,
            $$"""
            CREATE FUNCTION park_bulk_commit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(5123073);
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER park_bulk_commit BEFORE INSERT ON "ProductUpdateOutbox"
                FOR EACH ROW WHEN (NEW."ProductId" = {{first.Id}}) EXECUTE FUNCTION park_bulk_commit();
            """, ct);
        await using var locker = await OpenDatabaseAsync(ct);
        await using var reservation = await locker.BeginTransactionAsync(ct);
        await ExecuteAsync(locker, "SELECT pg_advisory_xact_lock(5123073)", ct);
        var winner = BulkStatusAsync(client,
            [new(second.Id, secondBefore.Tag, "Bulk second", 25m), new(first.Id, firstBefore.Tag, "Bulk first", 24m)], ct);
        Task<HttpStatusCode>? loser = null;
        try
        {
            await WaitForBlockedWritersAsync(inspector, ct, winner);
            loser = operation switch
            {
                "update" => UpdateStatusAsync(client, first.Id, firstBefore.Tag, ct),
                "bulk" => BulkStatusAsync(client,
                    [new(first.Id, firstBefore.Tag, "Competing first", 1m), new(second.Id, secondBefore.Tag, "Competing second", 2m)], ct),
                "delete" => DeleteStatusAsync(client, first.Id, firstBefore.Tag, ct),
                _ => throw new InvalidOperationException("Unknown test operation.")
            };
            await WaitForBlockedWritersAsync(inspector, ct, winner, loser);
            Assert.False(winner.IsCompleted);
            Assert.False(loser.IsCompleted);
            Assert.Equal(firstBefore, await ReadAsync(client, first.Id, ct));
            Assert.Equal(secondBefore, await ReadAsync(client, second.Id, ct));
            Assert.Empty(await ReadOutboxAsync(inspector, ct));
            Assert.Equal(disjointBefore, await ReadAsync(client, disjoint.Id, ct));
            Assert.Equal(HttpStatusCode.NoContent, await UpdateStatusAsync(client, disjoint.Id, disjointBefore.Tag, ct));
            Assert.NotEqual(disjointBefore.Tag, (await ReadAsync(client, disjoint.Id, ct)).Tag);
            Assert.False(winner.IsCompleted);

            await reservation.RollbackAsync(ct);
            Assert.Equal(HttpStatusCode.OK, await winner);
            Assert.Equal(HttpStatusCode.PreconditionFailed, await loser);
            Assert.Equal("Bulk first", (await ReadAsync(client, first.Id, ct)).Product.Name);
            Assert.Equal("Bulk second", (await ReadAsync(client, second.Id, ct)).Product.Name);
            var events = await ReadOutboxAsync(inspector, ct);
            Assert.Equal(new[] { first.Id, second.Id, disjoint.Id }, events.Select(entry => entry.ProductId));
            Assert.Equal(0L, await ReadDeletionCountAsync(inspector, ct));
        }
        finally
        {
            await deadline.CancelAsync();
            await reservation.DisposeAsync();
            await DrainWritesAsync(winner, loser);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Obligation", "PROD-07-CONFLICT")]
    [Trait("Obligation", "PROD-07-NOTFOUND")]
    public async Task Earlier_single_write_prevents_other_batch_changes_and_never_resurrects_a_deletion(bool remove)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = await SeedProductAsync(inspector, ct);
        var second = await SeedProductAsync(inspector, ct);
        var firstBefore = await ReadAsync(client, first.Id, ct);
        var secondBefore = await ReadAsync(client, second.Id, ct);
        await ExecuteAsync(inspector,
            $$"""
            CREATE FUNCTION park_bulk_racing_single_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(5123074);
                RETURN {{(remove ? "OLD" : "NEW")}};
            END;
            $$;
            CREATE TRIGGER park_bulk_racing_single_write BEFORE {{(remove ? "DELETE" : "UPDATE")}} ON "Products"
                FOR EACH ROW EXECUTE FUNCTION park_bulk_racing_single_write();
            """, ct);
        await using var locker = await OpenDatabaseAsync(ct);
        await using var reservation = await locker.BeginTransactionAsync(ct);
        await ExecuteAsync(locker, "SELECT pg_advisory_xact_lock(5123074)", ct);
        var single = remove
            ? DeleteStatusAsync(client, second.Id, secondBefore.Tag, ct)
            : UpdateStatusAsync(client, second.Id, secondBefore.Tag, ct);
        Task? bulk = null;
        try
        {
            await WaitForBlockedWritersAsync(inspector, ct, single);
            var response = SendBulkAsync(client,
                [new(first.Id, firstBefore.Tag, "Should roll back", 25m), new(second.Id, secondBefore.Tag, "No resurrection", 26m)], ct);
            bulk = response;
            await WaitForBlockedWritersAsync(inspector, ct, single, response);
            await reservation.RollbackAsync(ct);
            Assert.Equal(HttpStatusCode.NoContent, await single);
            using var rejected = await response;
            await AssertTargetProblemAsync(rejected, remove ? HttpStatusCode.NotFound : HttpStatusCode.PreconditionFailed,
                1, second.Id, ct);
            Assert.Equal(firstBefore, await ReadAsync(client, first.Id, ct));
            var updates = await ReadOutboxAsync(inspector, ct);
            if (remove)
            {
                using var absent = await client.GetAsync($"/api/products/{second.Id}", ct);
                Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
                Assert.Empty(updates);
                Assert.Equal(1L, await ReadDeletionCountAsync(inspector, ct));
            }
            else
            {
                Assert.Equal(new Product(second.Id, "Reading Lamp", 19.95m), (await ReadAsync(client, second.Id, ct)).Product);
                var update = Assert.Single(updates);
                Assert.Equal((second.Id, "Reading Lamp", 19.95m), (update.ProductId, update.Name, update.Price));
                Assert.Equal(0L, await ReadDeletionCountAsync(inspector, ct));
            }
        }
        finally
        {
            await deadline.CancelAsync();
            await reservation.DisposeAsync();
            await DrainWritesAsync(single, bulk);
        }
    }

    private static async Task<HttpStatusCode> BulkStatusAsync(HttpClient client, BatchItem[] input, CancellationToken ct)
    {
        using var response = await SendBulkAsync(client, input, ct);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> UpdateStatusAsync(HttpClient client, int id, string tag, CancellationToken ct)
    {
        using var response = await SendUpdateAsync(client, id, ValidProduct, [tag], ct);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> DeleteStatusAsync(HttpClient client, int id, string tag, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/products/{id}");
        request.Headers.IfMatch.ParseAdd(tag);
        using var response = await client.SendAsync(request, ct);
        return response.StatusCode;
    }

    private static async Task<long> ReadDeletionCountAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""SELECT count(*) FROM "ProductDeletionOutbox" """, connection);
        return Assert.IsType<long>(await command.ExecuteScalarAsync(ct));
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task WaitForBlockedWritersAsync(NpgsqlConnection connection, CancellationToken ct, params Task[] writers)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
                AND (position('"Products"' in query) > 0 OR position('INSERT INTO "ProductUpdateOutbox"' in query) > 0)
            """, connection);
        using var ticks = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (Assert.IsType<long>(await command.ExecuteScalarAsync(ct)) < writers.Length)
        {
            Assert.All(writers, writer => Assert.False(writer.IsCompleted, "A request completed before acquiring its expected database lock."));
            await ticks.WaitForNextTickAsync(ct);
        }
    }

    private static async Task DrainWritesAsync(Task first, Task? second)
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
