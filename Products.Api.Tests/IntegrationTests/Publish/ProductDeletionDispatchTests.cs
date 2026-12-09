using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Products.Api.Products.Events;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductOutboxTests
{
    private const string DeletionTraceId = "00fcad4422464df2b2dc5681573af83d";
    private const string DeletionTraceParent = "00-" + DeletionTraceId + "-a16a241686ae4399-01";
    private const string SensitiveTraceState = "synthetic-private-tracestate";

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [Trait("Obligation", "PROD-05-DELIVERY")]
    [Trait("Obligation", "PROD-05-RETRY")]
    [Trait("Obligation", "PROD-05-DIAGNOSTICS")]
    public async Task Given_a_deleted_product_When_publication_retries_and_restarts_Then_the_same_event_and_trace_are_confirmed(
        bool includeTraceParent, bool samplePublicationSpans)
    {
        using var schedule = StartSchedule(TestContext.Current.CancellationToken);
        var token = schedule.Token;
        using var requestLogs = new ProductOperationLogObserver();
        using var recoveryLogs = new ProductOperationLogObserver();
        using var listener = samplePublicationSpans ? new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Products.Api.Products.Publish",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.Parent.IsRemote
                ? ActivitySamplingResult.AllData : ActivitySamplingResult.None
        } : null;
        if (listener is not null)
        {
            ActivitySource.AddActivityListener(listener);
        }
        var clock = new DispatchTestClock();
        var publisher = new ControlledDeletionPublisher();
        await using var connection = await OpenDatabaseAsync(token);
        DeletionOutboxState interrupted;
        DeletionPublication first;
        DeletionPublication second;
        ProductOperationLog committed;

        await using (var host = CreateDeletionPublisherFactory(publisher, requestLogs, clock))
        using (var client = CreateAuthenticatedClient(host))
        {
            using var created = await client.PostAsJsonAsync("/api/products", new { name = SensitiveProductName, price = 3m }, token);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var product = Assert.IsType<Product>(await created.Content.ReadFromJsonAsync<Product>(token));
            var expectedVersion = (await ReadProductAsync(connection, product.Id, token)).Version;
            var currentTag = await ReadTagAsync(client, product.Id, token);
            await clock.WaitForTimerAsync(IdlePoll, token);
            using var deleted = await DeleteForPublicationAsync(client, product.Id, currentTag, token, includeTraceParent);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

            var pending = await ReadDeletionOutboxAsync(connection, token);
            Assert.Equal((product.Id, expectedVersion), (pending.Event.ProductId, pending.Event.ProductVersion));
            Assert.NotEqual(Guid.Empty, pending.Event.EventId);
            Assert.Equal(TimeSpan.Zero, pending.Event.OccurredAt.Offset);
            Assert.False(pending.ProductExists);
            Assert.Equal(0L, pending.Attempts);
            Assert.Null(pending.PublishedAt);
            Assert.Null(pending.Claim);
            committed = Assert.Single(requestLogs.Snapshot, entry => entry.Name == "ProductDeletionCommitted");
            Assert.Equal(pending.Event.EventId, Assert.IsType<Guid>(committed.Fields["EventId"]));
            Assert.Equal(product.Id, Assert.IsType<int>(committed.Fields["ProductId"]));
            Assert.Equal(expectedVersion, Assert.IsType<long>(committed.Fields["ProductVersion"]));
            var traceId = committed.Context.TraceId.ToHexString();
            Assert.NotEqual(default, committed.Context.TraceId);
            Assert.Equal(traceId, Assert.IsType<string>(committed.Fields["TraceId"]));
            if (includeTraceParent)
            {
                Assert.Equal(DeletionTraceId, traceId);
            }
            var storedParent = Assert.IsType<string>(pending.RequestTraceParent);
            Assert.True(ActivityContext.TryParse(storedParent, traceState: null, isRemote: false, out var stored));
            Assert.Equal(committed.Context.TraceId, stored.TraceId);
            Assert.Equal(committed.Context.SpanId, stored.SpanId);
            Assert.DoesNotContain(SensitiveTraceState, storedParent, StringComparison.Ordinal);

            clock.Advance(IdlePoll);
            first = await publisher.NextAsync(token);
            AssertDeletionAttempt(first, pending.Event, committed, 1, samplePublicationSpans);
            await clock.WaitForTimerAsync(PublishDeadline, token);
            first.Fail();
            await requestLogs.WaitForAsync(pending.Event.EventId, 1, token, "OutboxRetryScheduled");
            await clock.WaitForTimerAsync(IdlePoll, token);
            var retry = await ReadDeletionOutboxAsync(connection, token);
            Assert.Equal(pending.Event, retry.Event);
            Assert.Equal(pending.RequestTraceParent, retry.RequestTraceParent);
            Assert.Equal(1L, retry.Attempts);
            Assert.Null(retry.PublishedAt);
            Assert.Null(retry.Claim);
            Assert.True(retry.AvailableAt > pending.AvailableAt);

            await MakeDeletionEligibleAsync(connection, pending.Event.EventId, token);
            clock.Advance(IdlePoll);
            second = await publisher.NextAsync(token);
            AssertDeletionAttempt(second, pending.Event, committed, 2, samplePublicationSpans);
            await clock.WaitForTimerAsync(PublishDeadline, token);
            interrupted = await ReadDeletionOutboxAsync(connection, token);
            Assert.Equal(2L, interrupted.Attempts);
            Assert.NotNull(interrupted.Claim);
            Assert.Null(interrupted.PublishedAt);
            // The adapter received the event. Stop the host while the adapter still holds confirmation.
        }

        Assert.True(second.CancellationToken.IsCancellationRequested);
        Assert.Equal(interrupted, await ReadDeletionOutboxAsync(connection, token));
        var recoveryClock = new DispatchTestClock();
        var recoveryPublisher = new ControlledDeletionPublisher();
        await using var recovery = CreateDeletionPublisherFactory(recoveryPublisher, recoveryLogs, recoveryClock);
        using var restartedClient = CreateAuthenticatedClient(recovery);
        await recoveryClock.WaitForTimerAsync(IdlePoll, token);
        Assert.Equal(interrupted, await ReadDeletionOutboxAsync(connection, token));
        await MakeDeletionEligibleAsync(connection, interrupted.Event.EventId, token);
        recoveryClock.Advance(IdlePoll);
        var third = await recoveryPublisher.NextAsync(token);
        AssertDeletionAttempt(third, interrupted.Event, committed, 3, samplePublicationSpans);
        Assert.Equal(3, new[] { first.Activity.SpanId, second.Activity.SpanId, third.Activity.SpanId }.Distinct().Count());
        var beforeConfirmation = await ReadDeletionOutboxAsync(connection, token);
        Assert.Equal(3L, beforeConfirmation.Attempts);
        Assert.Null(beforeConfirmation.PublishedAt);
        Assert.NotNull(beforeConfirmation.Claim);
        Assert.NotEqual(interrupted.Claim, beforeConfirmation.Claim);

        third.Confirm();
        await recoveryLogs.WaitForAsync(third.Event.EventId, 3, token, "OutboxPublished");
        var published = await ReadDeletionOutboxAsync(connection, token);
        Assert.Equal(interrupted.Event, published.Event);
        Assert.Equal(interrupted.RequestTraceParent, published.RequestTraceParent);
        Assert.True(Assert.IsType<DateTimeOffset>(published.PublishedAt) >= published.Event.OccurredAt);
        Assert.Null(published.Claim);
        Assert.Equal(3L, published.Attempts);
        Assert.False(published.ProductExists);
        using var removed = await restartedClient.GetAsync($"/api/products/{third.Event.ProductId}", token);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        Assert.DoesNotContain(requestLogs.Snapshot, entry => entry.Name == "OutboxPublished");
        Assert.All(requestLogs.Snapshot.Concat(recoveryLogs.Snapshot)
            .Where(entry => entry.Fields.TryGetValue("EventId", out var id) && Equals(id, third.Event.EventId)),
            entry =>
            {
                Assert.Null(entry.Exception);
                Assert.Equal(committed.Context.TraceId.ToHexString(), Assert.IsType<string>(entry.Fields["TraceId"]));
                foreach (var value in entry.Fields.Values.Select(value => value?.ToString() ?? "").Append(entry.Message))
                {
                    Assert.DoesNotContain(ApiKey, value, StringComparison.Ordinal);
                    Assert.DoesNotContain(SensitiveProductName, value, StringComparison.Ordinal);
                    Assert.DoesNotContain(SensitivePublisherDetails, value, StringComparison.Ordinal);
                    Assert.DoesNotContain(SensitiveTraceState, value, StringComparison.Ordinal);
                    Assert.DoesNotContain(DeletionTraceParent, value, StringComparison.Ordinal);
                }
            });
    }

    [Fact]
    [Trait("Obligation", "PROD-05-COMPATIBILITY")]
    public async Task Given_an_update_only_adapter_When_both_event_kinds_are_pending_Then_only_the_supported_update_is_confirmed()
    {
        using var schedule = StartSchedule(TestContext.Current.CancellationToken);
        var token = schedule.Token;
        var clock = new DispatchTestClock();
        var updateOnlyPublisher = new ControlledPublisher();
        using var logs = new ProductOperationLogObserver();
        await using var host = CreatePublisherFactory(updateOnlyPublisher, logs, clock);
        using var client = CreateAuthenticatedClient(host);
        await using var connection = await OpenDatabaseAsync(token);
        var product = await SeedProductAsync(connection, token);
        await clock.WaitForTimerAsync(IdlePoll, token);
        var before = await ReadTagAsync(client, product.Id, token);
        using var updated = await PutAsync(client, product.Id, "Compatible update", 42m, before, token);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var current = await ReadTagAsync(client, product.Id, token);
        using var deleted = await DeleteForPublicationAsync(client, product.Id, current, token, includeTraceParent: false);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var updateRow = Assert.Single(await ReadOutboxAsync(connection, token));
        var deletion = await ReadDeletionOutboxAsync(connection, token);
        Assert.Equal(updateRow.ProductVersion, deletion.Event.ProductVersion);
        Assert.NotEqual(updateRow.EventId, deletion.Event.EventId);
        Assert.False(deletion.ProductExists);

        clock.Advance(IdlePoll);
        var delivered = await updateOnlyPublisher.NextAsync(token);
        Assert.Equal(new ProductUpdatedEvent(updateRow.EventId, product.Id, updateRow.ProductVersion, "Compatible update", 42m),
            delivered.Event);
        delivered.Confirm();
        await logs.WaitForAsync(updateRow.EventId, 1, token, "OutboxPublished");
        await logs.WaitForAsync(deletion.Event.EventId, 1, token, "OutboxRetryScheduled");

        Assert.NotNull(Assert.Single(await ReadOutboxAsync(connection, token)).PublishedAt);
        var pending = await ReadDeletionOutboxAsync(connection, token);
        Assert.Equal(deletion.Event, pending.Event);
        Assert.Equal(1L, pending.Attempts);
        Assert.Null(pending.Claim);
        Assert.Null(pending.PublishedAt);
        Assert.Equal(delivered.Event, Assert.Single(updateOnlyPublisher.Accepted));
    }

    [Fact]
    [Trait("Obligation", "PROD-05-COMPATIBILITY")]
    [Trait("Obligation", "PROD-05-DELIVERY")]
    public async Task Given_a_deletion_claim_fails_When_updates_are_pending_Then_update_delivery_continues()
    {
        using var schedule = StartSchedule(TestContext.Current.CancellationToken);
        var token = schedule.Token;
        var clock = new DispatchTestClock();
        var updates = new ControlledPublisher();
        var publisher = new ControlledDeletionPublisher(updates);
        using var logs = new ProductOperationLogObserver();
        await using var host = CreateDeletionPublisherFactory(publisher, logs, clock);
        using var client = CreateAuthenticatedClient(host);
        await using var connection = await OpenDatabaseAsync(token);
        var product = await SeedProductAsync(connection, token);
        await clock.WaitForTimerAsync(IdlePoll, token);
        await ExecuteAsync(connection,
            """
            CREATE FUNCTION deny_deletion_test_claim() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'synthetic-deletion-claim-rejection';
            END;
            $$;
            CREATE TRIGGER deny_deletion_test_claim BEFORE UPDATE OF "ClaimToken" ON "ProductDeletionOutbox"
                FOR EACH ROW WHEN (NEW."ClaimToken" IS NOT NULL) EXECUTE FUNCTION deny_deletion_test_claim();
            """, token);
        for (var price = 1; price <= 2; price++)
        {
            var tag = await ReadTagAsync(client, product.Id, token);
            using var response = await PutAsync(client, product.Id, "Compatible update", price, tag, token);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        var lastTag = await ReadTagAsync(client, product.Id, token);
        using var deleted = await DeleteForPublicationAsync(client, product.Id, lastTag, token, includeTraceParent: false);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var deletion = await ReadDeletionOutboxAsync(connection, token);
        var pendingUpdates = await ReadOutboxAsync(connection, token);
        Assert.Equal(2, pendingUpdates.Count);
        Assert.False(deletion.ProductExists);

        clock.Advance(IdlePoll);
        var first = await updates.NextAsync(token);
        await clock.WaitForTimerAsync(PublishDeadline, token);
        first.Confirm();
        var failure = await logs.WaitForAsync(entry => entry.Name == "OutboxClaimFailure", token);
        Assert.Equal("Deletion", failure.Fields["EventKind"]?.ToString());
        Assert.Null(failure.Exception);
        Assert.DoesNotContain("synthetic-deletion-claim-rejection", failure.Message, StringComparison.Ordinal);
        // The second update must reach the adapter while the deletion trigger still rejects claims.
        var second = await updates.NextAsync(token);
        await clock.WaitForTimerAsync(PublishDeadline, token);
        Assert.NotEqual(first.Event.EventId, second.Event.EventId);
        second.Confirm();
        await logs.WaitForAsync(second.Event.EventId, 1, token, "OutboxPublished");
        await clock.WaitForTimerAsync(IdlePoll, token);

        var confirmedUpdates = await ReadOutboxAsync(connection, token);
        Assert.Equal(pendingUpdates.Select(row => row.EventId), confirmedUpdates.Select(row => row.EventId));
        Assert.All(confirmedUpdates, row =>
        {
            Assert.NotNull(row.PublishedAt);
            Assert.Equal(1L, row.AttemptCount);
            Assert.Null(row.ClaimToken);
        });
        Assert.Equal(deletion, await ReadDeletionOutboxAsync(connection, token));

        await ExecuteAsync(connection,
            """DROP TRIGGER deny_deletion_test_claim ON "ProductDeletionOutbox" """, token);
        clock.Advance(IdlePoll);
        var recovered = await publisher.NextAsync(token);
        Assert.Equal(deletion.Event, recovered.Event);
        recovered.Confirm();
        await logs.WaitForAsync(deletion.Event.EventId, 1, token, "OutboxPublished");
        var confirmed = await ReadDeletionOutboxAsync(connection, token);
        Assert.Equal(deletion.Event, confirmed.Event);
        Assert.NotNull(confirmed.PublishedAt);
        Assert.Null(confirmed.Claim);
        Assert.Equal(1L, confirmed.Attempts);
    }

    [Fact]
    [Trait("Obligation", "PROD-05-DELIVERY")]
    [Trait("Obligation", "PROD-05-COMPATIBILITY")]
    public async Task Given_both_outboxes_have_a_backlog_When_dispatching_Then_both_event_kinds_progress()
    {
        using var schedule = StartSchedule(TestContext.Current.CancellationToken);
        var token = schedule.Token;
        var clock = new DispatchTestClock();
        var publisher = new MixedBacklogPublisher();
        using var logs = new ProductOperationLogObserver();
        await using var host = CreateDeletionPublisherFactory(publisher, logs, clock);
        using var client = CreateAuthenticatedClient(host);
        await using var connection = await OpenDatabaseAsync(token);
        await clock.WaitForTimerAsync(IdlePoll, token);

        for (var index = 0; index < 2; index++)
        {
            var product = await SeedProductAsync(connection, token);
            var version = await ReadTagAsync(client, product.Id, token);
            using var updated = await PutAsync(client, product.Id, "Backlog item", 42m, version, token);
            Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
            var current = await ReadTagAsync(client, product.Id, token);
            using var deleted = await DeleteForPublicationAsync(client, product.Id, current, token, includeTraceParent: false);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        var queued = await ReadMixedBacklogAsync(connection, token);
        Assert.Equal(2, queued.Count(row => row.IsDeletion));
        Assert.Equal(2, queued.Count(row => !row.IsDeletion));
        Assert.All(queued, row =>
        {
            Assert.False(row.Confirmed);
            Assert.True(row.Eligible);
        });

        clock.Advance(IdlePoll);
        var first = await publisher.NextAsync(token);
        AssertBacklogActivity(first);
        first.Confirm();
        await logs.WaitForAsync(first.EventId, 1, token, "OutboxPublished");
        var second = await publisher.NextAsync(token);
        Assert.NotEqual(first.IsDeletion, second.IsDeletion);
        AssertBacklogActivity(second);
        second.Confirm();
        await logs.WaitForAsync(second.EventId, 1, token, "OutboxPublished");

        var after = await ReadMixedBacklogAsync(connection, token);
        Assert.Contains(after, row => row.EventId == first.EventId && row.IsDeletion == first.IsDeletion && row.Confirmed);
        Assert.Contains(after, row => row.EventId == second.EventId && row.IsDeletion == second.IsDeletion && row.Confirmed);
        Assert.Single(after, row => row.IsDeletion && !row.Confirmed);
        Assert.Single(after, row => !row.IsDeletion && !row.Confirmed);
    }

    [Fact]
    [Trait("Obligation", "PROD-05-DELIVERY")]
    [Trait("Obligation", "PROD-05-DIAGNOSTICS")]
    public async Task Given_a_pending_deletion_has_no_trace_context_When_published_Then_it_starts_a_new_trace()
    {
        using var schedule = StartSchedule(TestContext.Current.CancellationToken);
        var token = schedule.Token;
        var clock = new DispatchTestClock();
        var publisher = new ControlledDeletionPublisher();
        using var logs = new ProductOperationLogObserver();
        await using var host = CreateDeletionPublisherFactory(publisher, logs, clock);
        using var client = CreateAuthenticatedClient(host);
        await using var connection = await OpenDatabaseAsync(token);
        var product = await SeedProductAsync(connection, token);
        var tag = await ReadTagAsync(client, product.Id, token);
        await clock.WaitForTimerAsync(IdlePoll, token);
        using var response = await DeleteForPublicationAsync(client, product.Id, tag, token, includeTraceParent: false);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        // This case owns the database and has exactly one pending deletion event.
        await ExecuteAsync(connection, """UPDATE "ProductDeletionOutbox" SET "RequestTraceParent" = NULL""", token);
        var pending = await ReadDeletionOutboxAsync(connection, token);
        Assert.Null(pending.RequestTraceParent);
        Assert.Null(pending.PublishedAt);
        clock.Advance(IdlePoll);
        var attempt = await publisher.NextAsync(token);
        Assert.Equal(pending.Event, attempt.Event);
        AssertPublicationActivity(attempt.Activity, "Publish product deletion", attempt.Event.EventId, product.Id, 1);
        Assert.Equal(default, attempt.Activity.ParentSpanId);
        attempt.Confirm();
        await logs.WaitForAsync(attempt.Event.EventId, 1, token, "OutboxPublished");

        var confirmed = await ReadDeletionOutboxAsync(connection, token);
        Assert.Equal(pending.Event, confirmed.Event);
        Assert.Null(confirmed.RequestTraceParent);
        Assert.NotNull(confirmed.PublishedAt);
    }

    private static async Task<IReadOnlyList<(Guid EventId, bool IsDeletion, bool Confirmed, bool Eligible)>> ReadMixedBacklogAsync(
        NpgsqlConnection connection, CancellationToken token)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT "EventId", false, "PublishedAt" IS NOT NULL, "AvailableAt" <= statement_timestamp()
            FROM "ProductUpdateOutbox"
            UNION ALL
            SELECT "EventId", true, "PublishedAt" IS NOT NULL, "AvailableAt" <= statement_timestamp()
            FROM "ProductDeletionOutbox"
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<(Guid, bool, bool, bool)>();
        while (await reader.ReadAsync(token))
        {
            rows.Add((reader.GetGuid(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3)));
        }
        return rows;
    }

    private static async Task<HttpResponseMessage> DeleteForPublicationAsync(
        HttpClient client, int productId, string tag, CancellationToken token, bool includeTraceParent)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/products/{productId}");
        Assert.True(request.Headers.TryAddWithoutValidation("If-Match", tag));
        if (includeTraceParent)
        {
            Assert.True(request.Headers.TryAddWithoutValidation("traceparent", DeletionTraceParent));
            Assert.True(request.Headers.TryAddWithoutValidation("tracestate", $"fixture={SensitiveTraceState}"));
        }
        return await client.SendAsync(request, token);
    }

    private static async Task<DeletionOutboxState> ReadDeletionOutboxAsync(NpgsqlConnection connection, CancellationToken token)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT d."EventId", d."ProductId", d."ProductVersion", d."OccurredAt", d."RequestTraceParent",
                   d."ClaimToken", d."AvailableAt", d."AttemptCount", d."PublishedAt",
                   EXISTS (SELECT 1 FROM "Products" p WHERE p."Id" = d."ProductId")
            FROM "ProductDeletionOutbox" d
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        Assert.True(await reader.ReadAsync(token));
        var result = new DeletionOutboxState(
            new ProductDeletedEvent(reader.GetGuid(0), reader.GetInt32(1), reader.GetInt64(2),
                reader.GetFieldValue<DateTimeOffset>(3)),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetGuid(5),
            reader.GetFieldValue<DateTimeOffset>(6), reader.GetInt64(7),
            reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8), reader.GetBoolean(9));
        Assert.False(await reader.ReadAsync(token));
        return result;
    }

    private static async Task MakeDeletionEligibleAsync(NpgsqlConnection connection, Guid eventId, CancellationToken token)
    {
        // PostgreSQL owns eligibility. Move only this fixture's pending event past its delay or lease.
        await using var command = new NpgsqlCommand(
            """
            UPDATE "ProductDeletionOutbox"
            SET "AvailableAt" = clock_timestamp() - interval '1 second'
            WHERE "EventId" = $1 AND "PublishedAt" IS NULL
            """, connection);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = eventId });
        Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
    }

    private static void AssertDeletionAttempt(DeletionPublication attempt, ProductDeletedEvent expected,
        ProductOperationLog committed, long number, bool samplePublicationSpans)
    {
        Assert.Equal(expected, attempt.Event);
        var activity = attempt.Activity;
        Assert.Equal(samplePublicationSpans ? ActivityKind.Producer : ActivityKind.Internal, activity.Kind);
        AssertPublicationActivity(activity, "Publish product deletion", expected.EventId, expected.ProductId, number);
        Assert.Equal(committed.Context.TraceId, activity.TraceId);
        Assert.Equal(committed.Context.SpanId, activity.ParentSpanId);
        Assert.Null(activity.TraceStateString);
    }

    private static void AssertBacklogActivity(BacklogAttempt attempt) =>
        AssertPublicationActivity(attempt.Activity,
            attempt.IsDeletion ? "Publish product deletion" : "Publish product update",
            attempt.EventId, attempt.ProductId, 1);

    private static void AssertPublicationActivity(Activity activity, string operation, Guid eventId, int productId,
        long attempt)
    {
        Assert.Equal(ActivityIdFormat.W3C, activity.IdFormat);
        Assert.NotEqual(default, activity.TraceId);
        Assert.NotEqual(default, activity.SpanId);
        Assert.Equal(operation, activity.OperationName);
        Assert.Equal(eventId.ToString(), Assert.IsType<string>(activity.GetTagItem("messaging.message.id")));
        Assert.Equal(productId, Assert.IsType<int>(activity.GetTagItem("product.id")));
        Assert.Equal(attempt, Assert.IsType<long>(activity.GetTagItem("product.outbox.attempt")));
    }

    private WebApplicationFactory<Program> CreateDeletionPublisherFactory(IProductEventPublisher publisher,
        ProductOperationLogObserver logs, DispatchTestClock clock) =>
        CreateFactory(DigestsFor("a"), logs.Configure).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IProductEventPublisher>(publisher);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        }));

    private sealed record DeletionOutboxState(ProductDeletedEvent Event, string? RequestTraceParent, Guid? Claim,
        DateTimeOffset AvailableAt, long Attempts, DateTimeOffset? PublishedAt, bool ProductExists);

    private sealed class MixedBacklogPublisher : IProductEventPublisher
    {
        private readonly Channel<BacklogAttempt> attempts = Channel.CreateUnbounded<BacklogAttempt>();

        public Task PublishAsync(ProductUpdatedEvent productUpdated, CancellationToken cancellationToken) =>
            PublishAsync(new BacklogAttempt(productUpdated.EventId, productUpdated.ProductId, IsDeletion: false,
                Assert.IsType<Activity>(Activity.Current)), cancellationToken);

        public Task PublishAsync(ProductDeletedEvent productDeleted, CancellationToken cancellationToken) =>
            PublishAsync(new BacklogAttempt(productDeleted.EventId, productDeleted.ProductId, IsDeletion: true,
                Assert.IsType<Activity>(Activity.Current)), cancellationToken);

        private async Task PublishAsync(BacklogAttempt attempt, CancellationToken cancellationToken)
        {
            await attempts.Writer.WriteAsync(attempt, cancellationToken);
            await attempt.Completion.WaitAsync(cancellationToken);
        }

        public ValueTask<BacklogAttempt> NextAsync(CancellationToken cancellationToken) =>
            attempts.Reader.ReadAsync(cancellationToken);
    }

    private sealed record BacklogAttempt(Guid EventId, int ProductId, bool IsDeletion, Activity Activity)
    {
        private readonly TaskCompletionSource confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Completion => confirmation.Task;
        internal void Confirm() => confirmation.SetResult();
    }

    private sealed class ControlledDeletionPublisher(IProductEventPublisher? updatePublisher = null) : IProductEventPublisher
    {
        private readonly Channel<DeletionPublication> attempts = Channel.CreateUnbounded<DeletionPublication>();

        public Task PublishAsync(ProductUpdatedEvent productUpdated, CancellationToken cancellationToken) =>
            updatePublisher?.PublishAsync(productUpdated, cancellationToken)
            ?? throw new InvalidOperationException("This fixture expects a deletion event.");

        public async Task PublishAsync(ProductDeletedEvent productDeleted, CancellationToken cancellationToken)
        {
            var attempt = new DeletionPublication(productDeleted, cancellationToken, Assert.IsType<Activity>(Activity.Current));
            await attempts.Writer.WriteAsync(attempt, cancellationToken);
            await attempt.Completion.WaitAsync(cancellationToken);
        }

        public ValueTask<DeletionPublication> NextAsync(CancellationToken cancellationToken) =>
            attempts.Reader.ReadAsync(cancellationToken);
    }

    private sealed record DeletionPublication(ProductDeletedEvent Event, CancellationToken CancellationToken, Activity Activity)
    {
        private readonly TaskCompletionSource confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Completion => confirmation.Task;
        internal void Confirm() => confirmation.SetResult();
        internal void Fail() => confirmation.SetException(new InvalidOperationException(SensitivePublisherDetails));
    }
}
