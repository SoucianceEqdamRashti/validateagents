using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Products.Api.Products.Events;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductOutboxTests : ProductAuthenticationTest
{
    private const string UpdateTraceId = "74505c8d2b1f421b831fc652905405b2";
    private const string UpdateTraceParent = "00-" + UpdateTraceId + "-714352270bc941dd-01";

    [Fact]
    [Trait("Obligation", "P4-ATOMIC")]
    [Trait("Obligation", "P4-NO-PUBLISHER")]
    public async Task Given_valid_puts_When_versions_advance_Then_each_commits_one_immutable_event()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory(DigestsFor("a"), logs.Configure);
        using var client = CreateAuthenticatedClient(factory);
        var registrations = factory.Services.GetRequiredService<IServiceProviderIsService>();
        Assert.False(registrations.IsService(typeof(IProductEventPublisher)));
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var tag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var schedule = StartSchedule(cancellationToken);
        await logs.WaitForAsync(entry => entry.Name == "OutboxWorkerInactive", schedule.Token);

        using var firstUpdate = await PutAsync(client, product.Id, "  First lamp  ", 42.125m, tag,
            cancellationToken, UpdateTraceParent);
        Assert.Equal(HttpStatusCode.NoContent, firstUpdate.StatusCode);
        var firstEvent = Assert.Single(await ReadOutboxAsync(connection, cancellationToken));
        Assert.NotEqual(Guid.Empty, firstEvent.EventId);
        Assert.Equal((product.Id, 2L, "First lamp", 42.125m),
            (firstEvent.ProductId, firstEvent.ProductVersion, firstEvent.Name, firstEvent.Price));
        Assert.Null(firstEvent.PublishedAt);
        Assert.Equal(0L, firstEvent.AttemptCount);
        Assert.Equal((2L, "First lamp", 42.125m), await ReadProductAsync(connection, product.Id, cancellationToken));

        var nextTag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var secondUpdate = await PutAsync(client, product.Id, "Second lamp", 0m, nextTag,
            cancellationToken, UpdateTraceParent);

        Assert.Equal(HttpStatusCode.NoContent, secondUpdate.StatusCode);
        var events = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Collection(events, row => Assert.Equal(firstEvent, row), updated =>
        {
            Assert.NotEqual(Guid.Empty, updated.EventId);
            Assert.NotEqual(firstEvent.EventId, updated.EventId);
            Assert.Equal((product.Id, 3L, "Second lamp", 0m),
                (updated.ProductId, updated.ProductVersion, updated.Name, updated.Price));
            Assert.Null(updated.PublishedAt);
            Assert.Equal(0L, updated.AttemptCount);
        });
        Assert.Equal((3L, "Second lamp", 0m), await ReadProductAsync(connection, product.Id, cancellationToken));

        var unchangedTag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var unchangedValues = await PutAsync(client, product.Id, "Second lamp", 0m, unchangedTag, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, unchangedValues.StatusCode);
        var finalEvents = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Equal<OutboxRow>(events, finalEvents.Take(2));
        Assert.Equal(3, finalEvents.Count);
        Assert.Equal((product.Id, 4L, "Second lamp", 0m),
            (finalEvents[2].ProductId, finalEvents[2].ProductVersion, finalEvents[2].Name, finalEvents[2].Price));
        Assert.All(finalEvents, row =>
        {
            Assert.NotEqual(Guid.Empty, row.EventId);
            Assert.Null(row.ClaimToken);
            Assert.Null(row.PublishedAt);
            Assert.Equal(0L, row.AttemptCount);
        });
        Assert.Equal(3, finalEvents.Select(row => row.EventId).Distinct().Count());
        Assert.Equal((4L, "Second lamp", 0m), await ReadProductAsync(connection, product.Id, cancellationToken));

        var committed = logs.Snapshot.Where(entry => entry.Name == "ProductUpdateCommitted").ToArray();
        Assert.Equal(finalEvents.Select(row => row.EventId), committed.Select(entry => Assert.IsType<Guid>(entry.Fields["EventId"])));
        Assert.All(committed.Take(2), entry =>
        {
            Assert.Equal(UpdateTraceId, Assert.IsType<string>(entry.Fields["TraceId"]));
            Assert.Equal(product.Id, Assert.IsType<int>(entry.Fields["ProductId"]));
            Assert.DoesNotContain("lamp", entry.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    [Trait("Obligation", "P4-LEGACY-MIGRATION")]
    public async Task Given_a_versioned_database_When_migrated_Then_only_new_updates_emit_events()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        await ExecuteAsync(connection,
            """
            CREATE TABLE "__EFMigrationsHistory" (
                "MigrationId" character varying(150) NOT NULL PRIMARY KEY,
                "ProductVersion" character varying(32) NOT NULL
            );
            CREATE TABLE "Products" (
                "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                "Name" text NOT NULL,
                "Price" numeric NOT NULL,
                "Version" bigint NOT NULL DEFAULT 1
            );
            INSERT INTO "__EFMigrationsHistory" VALUES
                ('20261118221710_InitialProducts', '10.0.15'),
                ('20261201093601_AddProductVersion', '10.0.15');
            INSERT INTO "Products" ("Name", "Price", "Version") VALUES ('Legacy product', 18, 7);
            """, cancellationToken);
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        Assert.Equal((7L, "Legacy product", 18m), await ReadProductAsync(connection, 1, cancellationToken));
        Assert.Empty(await ReadOutboxAsync(connection, cancellationToken));
        using var created = await client.PostAsJsonAsync("/api/products", new { name = "New item", price = 3m },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Empty(await ReadOutboxAsync(connection, cancellationToken));

        var legacyTag = await ReadTagAsync(client, 1, cancellationToken);
        using var updated = await PutAsync(client, 1, "New legacy snapshot", 22m, legacyTag, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        Assert.Equal((8L, "New legacy snapshot", 22m), await ReadProductAsync(connection, 1, cancellationToken));
        var updateEvent = Assert.Single(await ReadOutboxAsync(connection, cancellationToken));
        Assert.Equal((1, 8L, "New legacy snapshot", 22m),
            (updateEvent.ProductId, updateEvent.ProductVersion, updateEvent.Name, updateEvent.Price));
    }

    [Fact]
    [Trait("Obligation", "P4-REJECT")]
    public async Task Given_existing_event_When_updates_are_rejected_Then_product_and_outbox_are_preserved()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        using var anonymous = factory.CreateClient();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var initialTag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var accepted = await PutAsync(client, product.Id, "Initial update", 9.5m, initialTag, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);

        var currentTag = await ReadTagAsync(client, product.Id, cancellationToken);
        var before = await ReadProductAsync(connection, product.Id, cancellationToken);
        var events = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Single(events);
        (HttpClient Client, int Id, string Name, string? Tag, HttpStatusCode Expected)[] rejected =
        [
            (anonymous, product.Id, "Denied", currentTag, HttpStatusCode.Unauthorized),
            (client, product.Id, " ", currentTag, HttpStatusCode.BadRequest),
            (client, 0, "Missing", currentTag, HttpStatusCode.NotFound),
            (client, product.Id, "No tag", null, HttpStatusCode.PreconditionRequired),
            (client, product.Id, "Malformed tag", "invalid", HttpStatusCode.BadRequest),
            (client, product.Id, "Stale version", initialTag, HttpStatusCode.PreconditionFailed)
        ];

        foreach (var (actor, id, name, tag, status) in rejected)
        {
            using var response = await PutAsync(actor, id, name, 12m, tag, cancellationToken);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(before, await ReadProductAsync(connection, product.Id, cancellationToken));
            Assert.Equal<OutboxRow>(events, await ReadOutboxAsync(connection, cancellationToken));
            Assert.Equal(currentTag, await ReadTagAsync(client, product.Id, cancellationToken));
        }
    }

    [Fact]
    [Trait("Obligation", "P4-CAS")]
    public async Task Given_updates_blocked_after_reading_the_same_version_When_released_Then_only_winner_records_an_event()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var clientA = CreateAuthenticatedClient(factory);
        using var clientB = CreateAuthenticatedClient(factory);
        await using var beforeAndAfter = await OpenDatabaseAsync(cancellationToken);
        await using var locker = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(beforeAndAfter, cancellationToken);
        var tag = await ReadTagAsync(clientA, product.Id, cancellationToken);
        using var schedule = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        schedule.CancelAfter(TimeSpan.FromSeconds(20));
        await using var transaction = await locker.BeginTransactionAsync(schedule.Token);
        await using var rowLock = new NpgsqlCommand("""SELECT "Id" FROM "Products" WHERE "Id" = $1 FOR UPDATE""", locker, transaction);
        rowLock.Parameters.Add(new NpgsqlParameter<int> { TypedValue = product.Id });
        Assert.Equal(product.Id, await rowLock.ExecuteScalarAsync(schedule.Token));
        var writeA = PutAsync(clientA, product.Id, "Writer A", 17m, tag, schedule.Token);
        var writeB = PutAsync(clientB, product.Id, "Writer B", 21m, tag, schedule.Token);
        try
        {
            // Both UPDATEs must reach a PostgreSQL lock wait before either can finish its compare-and-set.
            await using var blockedWriters = new NpgsqlCommand(
                """
                SELECT count(*) FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND query LIKE 'UPDATE "Products"%'
                """, beforeAndAfter);
            using var polls = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
            while ((long)(await blockedWriters.ExecuteScalarAsync(schedule.Token))! != 2)
            {
                await polls.WaitForNextTickAsync(schedule.Token);
            }

            Assert.Empty(await ReadOutboxAsync(beforeAndAfter, schedule.Token));
            Assert.Equal((1L, product.Name, product.Price),
                await ReadProductAsync(beforeAndAfter, product.Id, schedule.Token));
            await transaction.RollbackAsync(schedule.Token);

            using var responseA = await writeA;
            using var responseB = await writeB;
            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.PreconditionFailed],
                new[] { responseA.StatusCode, responseB.StatusCode }.Order());
            var winner = responseA.StatusCode == HttpStatusCode.NoContent ? ("Writer A", 17m) : ("Writer B", 21m);
            var saved = Assert.Single(await ReadOutboxAsync(beforeAndAfter, cancellationToken));
            Assert.Equal((product.Id, 2L, winner.Item1, winner.Item2),
                (saved.ProductId, saved.ProductVersion, saved.Name, saved.Price));
            Assert.Equal((2L, winner.Item1, winner.Item2),
                await ReadProductAsync(beforeAndAfter, product.Id, cancellationToken));
        }
        finally
        {
            await schedule.CancelAsync();
            await DrainRequestAsync(writeA);
            await DrainRequestAsync(writeB);
        }
    }

    [Fact]
    [Trait("Obligation", "P4-ROLLBACK")]
    public async Task Given_outbox_insert_is_rejected_When_update_fails_Then_product_and_event_roll_back()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory(DigestsFor("a"), logs.Configure);
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var initialTag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var accepted = await PutAsync(client, product.Id, "Prior committed update", 5m, initialTag, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        var currentTag = await ReadTagAsync(client, product.Id, cancellationToken);
        var before = await ReadProductAsync(connection, product.Id, cancellationToken);
        var events = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Single(events);
        await ExecuteAsync(connection,
            """
            CREATE FUNCTION deny_outbox_test_insert() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM "Products" p WHERE p."Id" = NEW."ProductId"
                    AND p."Version" = NEW."ProductVersion"
                    AND p."Name" = NEW."Name" AND p."Price" = NEW."Price"
                ) THEN
                    RAISE EXCEPTION 'synthetic-outbox-write-rejection';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER deny_outbox_test_insert BEFORE INSERT ON "ProductUpdateOutbox"
               FOR EACH ROW EXECUTE FUNCTION deny_outbox_test_insert();
            """, cancellationToken);

        using var rejected = await PutAsync(client, product.Id, "Would roll back", 19m, currentTag, cancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
        Assert.DoesNotContain("synthetic-outbox-write-rejection",
            await rejected.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        Assert.Equal(before, await ReadProductAsync(connection, product.Id, cancellationToken));
        Assert.Equal<OutboxRow>(events, await ReadOutboxAsync(connection, cancellationToken));
        Assert.Equal(currentTag, await ReadTagAsync(client, product.Id, cancellationToken));
        var committed = Assert.Single(logs.Snapshot, entry => entry.Name == "ProductUpdateCommitted");
        Assert.Equal(events[0].EventId, Assert.IsType<Guid>(committed.Fields["EventId"]));

        await ExecuteAsync(connection,
            """DROP TRIGGER deny_outbox_test_insert ON "ProductUpdateOutbox" """, cancellationToken);
        using var retry = await PutAsync(client, product.Id, "Recovered update", 23m, currentTag, cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        Assert.Equal((before.Version + 1, "Recovered update", 23m),
            await ReadProductAsync(connection, product.Id, cancellationToken));
        Assert.Collection(await ReadOutboxAsync(connection, cancellationToken),
            row => Assert.Equal(events[0], row),
            row => Assert.Equal((product.Id, before.Version + 1, "Recovered update", 23m),
                (row.ProductId, row.ProductVersion, row.Name, row.Price)));
    }

    private static async Task DrainRequestAsync(Task<HttpResponseMessage> request)
    {
        try
        {
            using var response = await request;
        }
        catch (OperationCanceledException)
        {
            // The test aborted before releasing the schedule.
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<string> ReadTagAsync(HttpClient client, int id, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync($"/api/products/{id}", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tag = Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(response.Headers.ETag);
        Assert.False(tag.IsWeak);
        return tag.Tag;
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, int id, string name, decimal price,
        string? tag, CancellationToken cancellationToken, string? traceParent = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{id}")
        {
            Content = JsonContent.Create(new { name, price })
        };
        if (tag is not null)
        {
            Assert.True(request.Headers.TryAddWithoutValidation("If-Match", tag));
        }

        if (traceParent is not null)
        {
            Assert.True(request.Headers.TryAddWithoutValidation("traceparent", traceParent));
        }

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<(long Version, string Name, decimal Price)> ReadProductAsync(
        NpgsqlConnection connection, int id, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """SELECT "Version", "Name", "Price" FROM "Products" WHERE "Id" = $1""", connection);
        command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = id });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        return (reader.GetInt64(0), reader.GetString(1), reader.GetDecimal(2));
    }

}
