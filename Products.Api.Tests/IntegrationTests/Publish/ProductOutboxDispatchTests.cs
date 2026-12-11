using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Threading.Channels;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Products.Api.Products.Events;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductOutboxTests
{
    private const string SensitivePublisherDetails = "synthetic-publisher-credential";
    private const string SensitiveProductName = "synthetic-private-product-name";
    private static readonly TimeSpan ScheduleLimit = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan IdlePoll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PublishDeadline = TimeSpan.FromSeconds(15);

    [Fact]
    [Trait("Obligation", "P4-OUTAGE-RETRY")]
    [Trait("Obligation", "P4-DIAGNOSTICS")]
    public async Task Given_publisher_failures_When_processing_recovers_Then_the_same_event_is_confirmed_and_logged_safely()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var publisher = new ControlledPublisher();
        var clock = new DispatchTestClock();
        using var logs = new ProductOperationLogObserver();
        using var spans = new PublicationSpanObserver();
        await using var factory = CreatePublisherFactory(publisher, logs, clock);
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var tag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var schedule = StartSchedule(cancellationToken);
        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);

        using var updated = await PutAsync(client, product.Id, SensitiveProductName, 31.25m, tag, schedule.Token);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        clock.Advance(IdlePoll);
        var first = await publisher.NextAsync(schedule.Token);
        await clock.WaitForTimerAsync(PublishDeadline, schedule.Token);
        var pending = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        var expected = new ProductUpdatedEvent(pending.EventId, product.Id, 2, SensitiveProductName, 31.25m);
        Assert.Equal(expected, first.Event);
        Assert.Null(pending.PublishedAt);
        Assert.Equal((2L, SensitiveProductName, 31.25m), await ReadProductAsync(connection, product.Id, schedule.Token));

        first.Fail();
        var firstDisposition = await ObserveDispositionAsync(factory, logs, pending.EventId, 1, schedule.Token);
        Assert.Equal("OutboxRetryScheduled", firstDisposition.Name);
        await spans.AssertCompletedAsync(first, 1, failed: true, schedule.Token);
        Assert.Null(Assert.Single(await ReadOutboxAsync(connection, schedule.Token)).PublishedAt);
        Assert.Empty(publisher.Accepted);
        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);
        await MakeEligibleAsync(connection, pending.EventId, schedule.Token, onlyUnclaimed: true);
        clock.Advance(IdlePoll);
        var second = await publisher.NextAsync(schedule.Token);
        await clock.WaitForTimerAsync(PublishDeadline, schedule.Token);
        Assert.Equal(expected, second.Event);
        second.Accept();
        second.Fail();
        var secondDisposition = await ObserveDispositionAsync(factory, logs, pending.EventId, 2, schedule.Token);
        Assert.Equal("OutboxRetryScheduled", secondDisposition.Name);
        await spans.AssertCompletedAsync(second, 2, failed: true, schedule.Token);
        var uncertain = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        Assert.Null(uncertain.PublishedAt);
        Assert.Equal(expected, Assert.Single(publisher.Accepted));
        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);
        await MakeEligibleAsync(connection, pending.EventId, schedule.Token, onlyUnclaimed: true);
        clock.Advance(IdlePoll);
        var third = await publisher.NextAsync(schedule.Token);
        await clock.WaitForTimerAsync(PublishDeadline, schedule.Token);
        Assert.Equal(expected, third.Event);
        third.Confirm();
        var published = await WaitForRowAsync(connection, pending.EventId,
            row => row.PublishedAt is not null, schedule.Token);
        await spans.AssertCompletedAsync(third, 3, failed: false, schedule.Token);
        Assert.Equal(3, new[] { first.Context.SpanId, second.Context.SpanId, third.Context.SpanId }.Distinct().Count());

        Assert.Equal(3, published.AttemptCount);
        Assert.Null(published.ClaimToken);
        Assert.Equal(pending.OccurredAt, published.OccurredAt);
        Assert.Equal(new[] { expected, expected }, publisher.Accepted);
        await AssertSafeRetryAndRecoveryLogsAsync(logs, pending.EventId, product.Id, schedule.Token);
        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);
        Assert.DoesNotContain(logs.Snapshot, entry => entry.Name == "OutboxClaimSuperseded");
    }

    [Fact]
    [Trait("Obligation", "P4-RESTART")]
    public async Task Given_an_interrupted_publication_When_a_new_host_starts_Then_it_recovers_the_same_event()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var originalPublisher = new ControlledPublisher();
        var clock = new DispatchTestClock();
        using var spans = new PublicationSpanObserver();
        using var requestLogs = new ProductOperationLogObserver();
        using var recoveryLogs = new ProductOperationLogObserver();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        ProductUpdatedEvent expected;
        OutboxRow interrupted;
        CancellationToken interruptedPublication;
        ActivityContext originalContext;
        using var schedule = StartSchedule(cancellationToken);

        await using (var originalHost = CreatePublisherFactory(originalPublisher, requestLogs, clock))
        using (var client = CreateAuthenticatedClient(originalHost))
        {
            var product = await SeedProductAsync(connection, schedule.Token);
            var tag = await ReadTagAsync(client, product.Id, schedule.Token);
            await clock.WaitForTimerAsync(IdlePoll, schedule.Token);
            using var updated = await PutAsync(client, product.Id, "Restart lamp", 10m, tag, schedule.Token,
                UpdateTraceParent);
            Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
            clock.Advance(IdlePoll);
            var attempt = await originalPublisher.NextAsync(schedule.Token);
            await clock.WaitForTimerAsync(PublishDeadline, schedule.Token);
            interruptedPublication = attempt.CancellationToken;
            originalContext = attempt.Context;
            interrupted = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
            expected = new ProductUpdatedEvent(interrupted.EventId, product.Id, 2, "Restart lamp", 10m);
            Assert.Equal(expected, attempt.Event);
            Assert.Equal(expected.EventId.ToString(), attempt.MessageId);
            Assert.NotNull(interrupted.ClaimToken);
            attempt.Accept();
        }

        var betweenHosts = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        Assert.True(interruptedPublication.IsCancellationRequested);
        Assert.Equal(interrupted, betweenHosts);
        Assert.Equal(expected, Assert.Single(originalPublisher.Accepted));
        await MakeEligibleAsync(connection, betweenHosts.EventId, schedule.Token);
        var recoveryPublisher = new ControlledPublisher();
        await using var restartedHost = CreatePublisherFactory(recoveryPublisher, recoveryLogs);
        using var restartedClient = CreateAuthenticatedClient(restartedHost);
        var recovered = await recoveryPublisher.NextAsync(schedule.Token);
        Assert.Equal(expected, recovered.Event);
        Assert.Equal(expected.EventId.ToString(), recovered.MessageId);
        Assert.NotEqual(default, originalContext.SpanId);
        Assert.NotEqual(default, recovered.Context.SpanId);
        Assert.NotEqual(originalContext.SpanId, recovered.Context.SpanId);
        recovered.Confirm();

        var published = await WaitForRowAsync(connection, betweenHosts.EventId,
            row => row.PublishedAt is not null, schedule.Token);
        Assert.Equal(2, published.AttemptCount);
        Assert.Equal(expected, Assert.Single(recoveryPublisher.Accepted));
        await spans.AssertCompletedAsync(recovered, 2, failed: false, schedule.Token);

        var committed = Assert.Single(requestLogs.Snapshot, entry => entry.Name == "ProductUpdateCommitted");
        var recoveredLog = await recoveryLogs.WaitForAsync(expected.EventId, 2, schedule.Token, "OutboxPublished");
        Assert.Equal(UpdateTraceId, Assert.IsType<string>(committed.Fields["TraceId"]));
        Assert.Equal(recovered.Context.TraceId.ToHexString(), Assert.IsType<string>(recoveredLog.Fields["TraceId"]));
        Assert.Equal(expected.EventId, Assert.IsType<Guid>(committed.Fields["EventId"]));
        Assert.Equal(expected.ProductId, Assert.IsType<int>(recoveredLog.Fields["ProductId"]));
    }

    [Fact]
    [Trait("Obligation", "P4-DRAIN")]
    public async Task Given_multiple_pending_events_When_a_publisher_becomes_available_Then_each_event_is_confirmed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var schedule = StartSchedule(cancellationToken);
        var clock = new DispatchTestClock();
        using var offlineLogs = new ProductOperationLogObserver();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        IReadOnlyList<OutboxRow> offlineRows;
        await using (var offlineHost = CreateFactory(DigestsFor("a"), offlineLogs.Configure).WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            })))
        using (var client = CreateAuthenticatedClient(offlineHost))
        {
            var registrations = offlineHost.Services.GetRequiredService<IServiceProviderIsService>();
            Assert.False(registrations.IsService(typeof(IProductEventPublisher)));

            var completion = PublicationWorkerExecution(offlineHost);
            using var timerProbe = CancellationTokenSource.CreateLinkedTokenSource(schedule.Token);
            var idleTimer = clock.WaitForTimerAsync(IdlePoll, timerProbe.Token);
            var firstSignal = await Task.WhenAny(completion, idleTimer).WaitAsync(schedule.Token);
            timerProbe.Cancel();
            Assert.Same(completion, firstSignal);
            await completion;
            var warning = Assert.Single(offlineLogs.Snapshot, entry => entry.Name == "OutboxWorkerInactive");
            Assert.Contains("no publisher", warning.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("remain pending", warning.Message, StringComparison.OrdinalIgnoreCase);

            var product = await SeedProductAsync(connection, schedule.Token);
            foreach (var name in new[] { "Backlog item one", "Backlog item two" })
            {
                var tag = await ReadTagAsync(client, product.Id, schedule.Token);
                using var updated = await PutAsync(client, product.Id, name, 5m, tag, schedule.Token);
                Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
            }

            offlineRows = await ReadOutboxAsync(connection, schedule.Token);
            Assert.Equal(2, offlineRows.Count);
            Assert.All(offlineRows, row =>
            {
                Assert.Null(row.ClaimToken);
                Assert.Equal(0, row.AttemptCount);
                Assert.Null(row.PublishedAt);
            });
        }

        var pending = await ReadOutboxAsync(connection, schedule.Token);
        Assert.Equal<OutboxRow>(offlineRows, pending);
        Assert.Equal(2, pending.Count);
        Assert.All(pending, row => Assert.Null(row.PublishedAt));
        var expected = pending.Select(row => new ProductUpdatedEvent(row.EventId, row.ProductId, row.ProductVersion,
            row.Name, row.Price)).ToDictionary(value => value.EventId);
        var publisher = new ControlledPublisher();
        await using var onlineHost = CreatePublisherFactory(publisher);
        using var onlineClient = CreateAuthenticatedClient(onlineHost);
        var remaining = expected.Keys.ToHashSet();
        while (remaining.Count > 0)
        {
            var attempt = await publisher.NextAsync(schedule.Token);
            Assert.True(remaining.Remove(attempt.Event.EventId));
            Assert.Equal(expected[attempt.Event.EventId], attempt.Event);
            Assert.NotEqual(default, attempt.Context.TraceId);
            Assert.NotEqual(default, attempt.Context.SpanId);
            Assert.Equal(attempt.Event.EventId.ToString(), attempt.MessageId);
            attempt.Confirm();
            await WaitForRowAsync(connection, attempt.Event.EventId,
                row => row.PublishedAt is not null, schedule.Token);
        }

        var published = await ReadOutboxAsync(connection, schedule.Token);
        Assert.Equal(2, published.Count);
        Assert.All(published, row =>
        {
            Assert.NotNull(row.PublishedAt);
            Assert.Equal(1, row.AttemptCount);
        });
        Assert.Equal(expected.Keys.Order(), publisher.Accepted.Select(value => value.EventId).Order());
    }

    [Fact]
    [Trait("Obligation", "P4-DISPATCH-MATRIX-01")]
    public async Task Given_an_old_published_event_When_another_worker_claims_work_Then_only_pending_events_are_eligible()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var originalPublisher = new ControlledPublisher();
        int productId;
        await using (var originalHost = CreatePublisherFactory(originalPublisher))
        using (var originalClient = CreateAuthenticatedClient(originalHost))
        {
            var product = await SeedProductAsync(connection, cancellationToken);
            productId = product.Id;
            using var schedule = StartSchedule(cancellationToken);
            var tag = await ReadTagAsync(originalClient, productId, schedule.Token);
            using var firstUpdate = await PutAsync(originalClient, productId, "Already confirmed", 4m,
                tag, schedule.Token);
            Assert.Equal(HttpStatusCode.NoContent, firstUpdate.StatusCode);
            var firstAttempt = await originalPublisher.NextAsync(schedule.Token);
            firstAttempt.Confirm();
            await WaitForRowAsync(connection, firstAttempt.Event.EventId,
                row => row.PublishedAt is not null, schedule.Token);
        }

        await using (var offlineHost = CreateFactory())
        using (var offlineClient = CreateAuthenticatedClient(offlineHost))
        {
            var tag = await ReadTagAsync(offlineClient, productId, cancellationToken);
            using var secondUpdate = await PutAsync(offlineClient, productId, "Still pending", 6m,
                tag, cancellationToken);
            Assert.Equal(HttpStatusCode.NoContent, secondUpdate.StatusCode);
        }

        // Make the terminal row win the timestamp ordering if the claim omits its published-state filter.
        await ExecuteAsync(connection,
            """
            UPDATE "ProductUpdateOutbox"
            SET "AvailableAt" = 'epoch'::timestamptz
            WHERE "PublishedAt" IS NOT NULL
            """, cancellationToken);
        var before = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Equal(2, before.Count);
        var terminal = Assert.Single(before, row => row.PublishedAt is not null);
        var pending = Assert.Single(before, row => row.PublishedAt is null);
        Assert.True(terminal.AvailableAt < pending.AvailableAt);

        var laterPublisher = new ControlledPublisher();
        await using var laterHost = CreatePublisherFactory(laterPublisher);
        using var laterClient = CreateAuthenticatedClient(laterHost);
        using var resumed = StartSchedule(cancellationToken);
        var next = await laterPublisher.NextAsync(resumed.Token);
        Assert.Equal(new ProductUpdatedEvent(pending.EventId, productId, 3, "Still pending", 6m), next.Event);
        next.Confirm();
        await WaitForRowAsync(connection, pending.EventId, row => row.PublishedAt is not null, resumed.Token);
        Assert.Equal(terminal, Assert.Single(await ReadOutboxAsync(connection, resumed.Token),
            row => row.EventId == terminal.EventId));
        Assert.Equal(next.Event, Assert.Single(laterPublisher.Accepted));
    }

    [Fact]
    [Trait("Obligation", "P4-TIMEOUT")]
    public async Task Given_the_publisher_returns_after_its_token_expires_When_retried_Then_only_timely_confirmation_completes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var publisher = new ControlledPublisher(completeFirstOnCancellation: true);
        var clock = new DispatchTestClock();
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreatePublisherFactory(publisher, logs, clock);
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var tag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var schedule = StartSchedule(cancellationToken);
        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);

        using var updated = await PutAsync(client, product.Id, "Late confirmation", 21m, tag, schedule.Token);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var tick = TimeSpan.FromTicks(1);
        clock.Advance(IdlePoll - tick);
        Assert.Equal(0, Assert.Single(await ReadOutboxAsync(connection, schedule.Token)).AttemptCount);
        clock.Advance(tick);
        var first = await publisher.NextAsync(schedule.Token);
        await clock.WaitForTimerAsync(PublishDeadline, schedule.Token);
        clock.Advance(PublishDeadline - tick);
        Assert.False(first.CancellationToken.IsCancellationRequested);
        clock.Advance(tick);
        Assert.True(first.CancellationToken.IsCancellationRequested);
        var disposition = await ObserveDispositionAsync(factory, logs, first.Event.EventId, 1, schedule.Token);
        Assert.Equal("OutboxRetryScheduled", disposition.Name);
        Assert.Equal(first.Event, Assert.Single(publisher.Accepted));
        Assert.Null(Assert.Single(await ReadOutboxAsync(connection, schedule.Token)).PublishedAt);

        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);
        await MakeEligibleAsync(connection, first.Event.EventId, schedule.Token, onlyUnclaimed: true);
        clock.Advance(IdlePoll);
        var second = await publisher.NextAsync(schedule.Token);
        Assert.Equal(first.Event, second.Event);
        second.Confirm();
        var completed = await WaitForRowAsync(connection, first.Event.EventId,
            row => row.PublishedAt is not null, schedule.Token);
        Assert.Equal(2, completed.AttemptCount);
    }

    [Fact]
    [Trait("Obligation", "P4-INDEPENDENT-DISPATCH")]
    public async Task Given_one_worker_holds_a_live_claim_When_a_second_worker_runs_Then_it_can_publish_a_different_event()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var publisherA = new ControlledPublisher();
        var publisherB = new ControlledPublisher();
        await using var hostA = CreatePublisherFactory(publisherA);
        using var clientA = CreateAuthenticatedClient(hostA);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        using var schedule = StartSchedule(cancellationToken);
        var tagA = await ReadTagAsync(clientA, product.Id, schedule.Token);
        using var updateA = await PutAsync(clientA, product.Id, "First event", 11.5m, tagA, schedule.Token);
        Assert.Equal(HttpStatusCode.NoContent, updateA.StatusCode);
        var attemptA = await publisherA.NextAsync(schedule.Token);
        var held = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        Assert.NotNull(held.ClaimToken);

        await using var hostB = CreatePublisherFactory(publisherB);
        using var clientB = CreateAuthenticatedClient(hostB);
        var tagB = await ReadTagAsync(clientB, product.Id, schedule.Token);
        using var updateB = await PutAsync(clientB, product.Id, "Second event", 12.5m, tagB, schedule.Token);
        Assert.Equal(HttpStatusCode.NoContent, updateB.StatusCode);
        var attemptB = await publisherB.NextAsync(schedule.Token);

        Assert.NotEqual(attemptA.Event.EventId, attemptB.Event.EventId);
        Assert.Equal((product.Id, 3L, "Second event", 12.5m),
            (attemptB.Event.ProductId, attemptB.Event.ProductVersion, attemptB.Event.Name, attemptB.Event.Price));
        attemptB.Confirm();
        var completedB = await WaitForRowAsync(connection, attemptB.Event.EventId,
            row => row.PublishedAt is not null, schedule.Token);
        Assert.Equal(1, completedB.AttemptCount);
        Assert.Equal(held, (await ReadOutboxAsync(connection, schedule.Token))[0]);
        attemptA.Confirm();
        var completedA = await WaitForRowAsync(connection, attemptA.Event.EventId,
            row => row.PublishedAt is not null, schedule.Token);
        Assert.Equal(1, completedA.AttemptCount);
        Assert.Equal(attemptA.Event, Assert.Single(publisherA.Accepted));
        Assert.Equal(attemptB.Event, Assert.Single(publisherB.Accepted));
    }

    [Theory]
    [InlineData(PublicationResult.Confirmed, false)]
    [InlineData(PublicationResult.PreSendFailure, false)]
    [InlineData(PublicationResult.AcceptedWithoutConfirmation, false)]
    [InlineData(PublicationResult.PreSendFailure, true)]
    [Trait("Obligation", "P4-FENCE")]
    public async Task Given_a_claim_is_superseded_When_the_stale_worker_returns_Then_only_the_current_worker_changes_state(
        PublicationResult staleResult, bool currentPublishesFirst)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var publisherA = new ControlledPublisher();
        var publisherB = new ControlledPublisher();
        using var logs = new ProductOperationLogObserver();
        await using var hostA = CreatePublisherFactory(publisherA, logs);
        using var clientA = CreateAuthenticatedClient(hostA);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        using var schedule = StartSchedule(cancellationToken);
        var tag = await ReadTagAsync(clientA, product.Id, schedule.Token);
        using var updated = await PutAsync(clientA, product.Id, "Fenced event", 21m, tag, schedule.Token);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var stale = await publisherA.NextAsync(schedule.Token);
        var old = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        Assert.Equal(1, old.AttemptCount);
        Assert.NotNull(old.ClaimToken);

        await using var hostB = CreatePublisherFactory(publisherB);
        using var clientB = CreateAuthenticatedClient(hostB);
        await MakeEligibleAsync(connection, old.EventId, schedule.Token);
        var current = await publisherB.NextAsync(schedule.Token);
        Assert.Equal(stale.Event, current.Event);
        var claimed = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        Assert.Equal(2, claimed.AttemptCount);
        Assert.NotNull(claimed.ClaimToken);
        Assert.NotEqual(old.ClaimToken, claimed.ClaimToken);
        Assert.Null(claimed.PublishedAt);
        if (currentPublishesFirst)
        {
            current.Confirm();
            claimed = await WaitForRowAsync(connection, old.EventId,
                row => row.PublishedAt is not null, schedule.Token);
        }

        if (staleResult == PublicationResult.Confirmed)
        {
            stale.Confirm();
        }
        else
        {
            if (staleResult == PublicationResult.AcceptedWithoutConfirmation)
            {
                stale.Accept();
            }

            stale.Fail();
        }

        var staleDisposition = await ObserveDispositionAsync(hostA, logs, old.EventId, 1, schedule.Token);
        Assert.Equal("OutboxClaimSuperseded", staleDisposition.Name);
        Assert.Equal(claimed, Assert.Single(await ReadOutboxAsync(connection, schedule.Token)));
        if (!currentPublishesFirst)
        {
            current.Confirm();
        }

        var completed = await WaitForRowAsync(connection, old.EventId,
            row => row.PublishedAt is not null, schedule.Token);
        Assert.Equal(2, completed.AttemptCount);
        Assert.Null(completed.ClaimToken);
        Assert.Equal(current.Event, Assert.Single(publisherB.Accepted));
    }

    [Fact]
    [Trait("Obligation", "P4-DIAGNOSTICS")]
    public async Task Given_the_database_rejects_claims_When_the_fault_clears_Then_the_same_event_is_published()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var publisher = new ControlledPublisher();
        var clock = new DispatchTestClock();
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreatePublisherFactory(publisher, logs, clock);
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var tag = await ReadTagAsync(client, product.Id, cancellationToken);
        using var schedule = StartSchedule(cancellationToken);
        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);
        await ExecuteAsync(connection,
            """
            CREATE FUNCTION deny_outbox_test_claim() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW."ClaimToken" IS NOT NULL AND NEW."ClaimToken" IS DISTINCT FROM OLD."ClaimToken" THEN
                    RAISE EXCEPTION 'synthetic-claim-write-rejection';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER deny_outbox_test_claim BEFORE UPDATE ON "ProductUpdateOutbox"
               FOR EACH ROW EXECUTE FUNCTION deny_outbox_test_claim();
            """, schedule.Token);
        using var updated = await PutAsync(client, product.Id, "Retry claim", 19m, tag, schedule.Token);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var pending = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        Assert.Equal(0, pending.AttemptCount);
        Assert.Null(pending.ClaimToken);
        Assert.Null(pending.PublishedAt);

        clock.Advance(IdlePoll);
        await clock.WaitForTimerAsync(IdlePoll, schedule.Token);
        var failure = Assert.Single(logs.Snapshot, entry => entry.Name == "OutboxClaimFailure");
        Assert.Null(failure.Exception);
        Assert.Contains("claim", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("retry", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("synthetic-claim-write-rejection", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Snapshot, entry => entry.Name is "OutboxClaimed" or "OutboxPublished");
        Assert.Empty(publisher.Accepted);
        Assert.Equal(pending, Assert.Single(await ReadOutboxAsync(connection, schedule.Token)));

        await ExecuteAsync(connection,
            """DROP TRIGGER deny_outbox_test_claim ON "ProductUpdateOutbox" """, schedule.Token);
        clock.Advance(IdlePoll);
        var attempt = await publisher.NextAsync(schedule.Token);
        var expected = new ProductUpdatedEvent(pending.EventId, product.Id, 2, "Retry claim", 19m);
        Assert.Equal(expected, attempt.Event);
        attempt.Confirm();

        await logs.WaitForAsync(pending.EventId, 1, schedule.Token, "OutboxPublished");
        var published = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        Assert.Equal(pending.EventId, published.EventId);
        Assert.Equal(1, published.AttemptCount);
        Assert.Null(published.ClaimToken);
        Assert.NotNull(published.PublishedAt);
        Assert.Equal(expected, Assert.Single(publisher.Accepted));
    }

    [Fact]
    [Trait("Obligation", "P4-ACK-WRITE-FAILURE")]
    public async Task Given_publication_is_confirmed_but_the_ack_write_fails_When_retried_Then_the_same_event_remains_recoverable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var publisher = new ControlledPublisher();
        using var logs = new ProductOperationLogObserver();
        using var spans = new PublicationSpanObserver();
        await using var factory = CreatePublisherFactory(publisher, logs);
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        await ExecuteAsync(connection,
            """
            CREATE FUNCTION deny_outbox_test_ack() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF OLD."PublishedAt" IS NULL AND NEW."PublishedAt" IS NOT NULL THEN
                    RAISE EXCEPTION 'synthetic-ack-write-rejection';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER deny_outbox_test_ack BEFORE UPDATE ON "ProductUpdateOutbox"
               FOR EACH ROW EXECUTE FUNCTION deny_outbox_test_ack();
            """, cancellationToken);
        using var schedule = StartSchedule(cancellationToken);
        var tag = await ReadTagAsync(client, product.Id, schedule.Token);
        using var updated = await PutAsync(client, product.Id, "Retry acknowledgement", 19m, tag, schedule.Token);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var attempt = await publisher.NextAsync(schedule.Token);
        var claimed = Assert.Single(await ReadOutboxAsync(connection, schedule.Token));
        attempt.Confirm();

        await logs.WaitForAsync(claimed.EventId, 1, schedule.Token, "OutboxPersistenceFailure");
        await spans.AssertCompletedAsync(attempt, 1, failed: true, schedule.Token);
        Assert.Equal(claimed, Assert.Single(await ReadOutboxAsync(connection, schedule.Token)));
        Assert.DoesNotContain(logs.Snapshot, log => log.Name == "OutboxPublished");
        await ExecuteAsync(connection,
            """DROP TRIGGER deny_outbox_test_ack ON "ProductUpdateOutbox" """, schedule.Token);
        await MakeEligibleAsync(connection, claimed.EventId, schedule.Token);
        var retry = await publisher.NextAsync(schedule.Token);
        Assert.Equal(attempt.Event, retry.Event);
        retry.Confirm();

        var published = await WaitForRowAsync(connection, claimed.EventId,
            row => row.PublishedAt is not null, schedule.Token);
        Assert.Equal(2, published.AttemptCount);
        Assert.Null(published.ClaimToken);
        Assert.Equal(new[] { attempt.Event, attempt.Event }, publisher.Accepted);
        await spans.AssertCompletedAsync(retry, 2, failed: false, schedule.Token);
    }

    private sealed class PublicationSpanObserver : IDisposable
    {
        private readonly Channel<Activity> stopped = Channel.CreateUnbounded<Activity>();
        private readonly ActivityListener listener;

        public PublicationSpanObserver()
        {
            listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Products.Api.Products.Publish",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = activity => stopped.Writer.TryWrite(activity)
            };
            ActivitySource.AddActivityListener(listener);
        }

        public async Task AssertCompletedAsync(PublicationAttempt publication, long attempt,
            bool failed, CancellationToken cancellationToken)
        {
            Activity span;
            do
            {
                span = await stopped.Reader.ReadAsync(cancellationToken);
            }
            while (span.Context != publication.Context);

            Assert.Equal(ActivityKind.Producer, span.Kind);
            Assert.Equal(publication.Event.EventId.ToString(), span.GetTagItem("messaging.message.id"));
            Assert.Equal(publication.Event.ProductId, Assert.IsType<int>(span.GetTagItem("product.id")));
            Assert.Equal(attempt, Assert.IsType<long>(span.GetTagItem("product.outbox.attempt")));
            Assert.Equal(failed, span.Status == ActivityStatusCode.Error);
            Assert.DoesNotContain(SensitivePublisherDetails, span.StatusDescription ?? "", StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-ack-write-rejection", span.StatusDescription ?? "", StringComparison.Ordinal);
        }

        public void Dispose() => listener.Dispose();
    }

    private async Task AssertSafeRetryAndRecoveryLogsAsync(ProductOperationLogObserver logs, Guid eventId,
        int productId, CancellationToken cancellationToken)
    {
        await logs.WaitForAsync(eventId, 3, cancellationToken, "OutboxPublished");
        var entries = logs.Snapshot;
        Assert.Contains(entries, entry => entry.Matches(eventId, 1) && entry.Name == "OutboxClaimed");
        Assert.Contains(entries, entry => entry.Matches(eventId, 1) && entry.Name == "OutboxRetryScheduled");
        Assert.Contains(entries, entry => entry.Matches(eventId, 2) && entry.Name == "OutboxRetryScheduled");
        Assert.Single(entries, entry => entry.Matches(eventId, 3) && entry.Name == "OutboxPublished");
        Assert.All(entries.Where(entry => entry.Name.StartsWith("Outbox", StringComparison.Ordinal)), entry =>
        {
            Assert.Null(entry.Exception);
            Assert.Equal(productId, Assert.IsType<int>(entry.Fields["ProductId"]));
            Assert.Matches("^[0-9a-f]{32}$", Assert.IsType<string>(entry.Fields["TraceId"]));
            Assert.All(entry.Fields.Keys, key =>
                Assert.Contains(key, new[] { "EventId", "ProductId", "TraceId", "Attempt", "{OriginalFormat}" }));
            foreach (var value in entry.Fields.Values.Select(value => value?.ToString()).Append(entry.Message))
            {
                Assert.DoesNotContain(SensitivePublisherDetails, value ?? "", StringComparison.Ordinal);
                Assert.DoesNotContain(SensitiveProductName, value ?? "", StringComparison.Ordinal);
                Assert.DoesNotContain(ApiKey, value ?? "", StringComparison.Ordinal);
            }
        });
    }

    public enum PublicationResult
    {
        Confirmed,
        PreSendFailure,
        AcceptedWithoutConfirmation,
    }

    private WebApplicationFactory<Program> CreatePublisherFactory(ControlledPublisher publisher,
        ProductOperationLogObserver? logs = null, TimeProvider? clock = null) =>
        CreateFactory(DigestsFor("a"), logs is null ? null : logs.Configure)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IProductEventPublisher>(publisher);
                if (clock is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(clock);
                }
            }));

    private sealed class DispatchTestClock : FakeTimeProvider
    {
        private readonly Channel<TimeSpan> timers = Channel.CreateUnbounded<TimeSpan>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            timers.Writer.TryWrite(dueTime);
            return timer;
        }

        public async Task WaitForTimerAsync(TimeSpan dueTime, CancellationToken watchdog) =>
            Assert.Equal(dueTime, await timers.Reader.ReadAsync(watchdog));
    }

    private static CancellationTokenSource StartSchedule(CancellationToken cancellationToken)
    {
        var schedule = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        schedule.CancelAfter(ScheduleLimit);
        return schedule;
    }

    private static Task PublicationWorkerExecution(WebApplicationFactory<Program> host)
    {
        var worker = Assert.Single(host.Services.GetServices<IHostedService>().OfType<BackgroundService>(),
            service => service.GetType().FullName == "Products.Api.Products.Events.ProductUpdateDispatcher");
        return Assert.IsAssignableFrom<Task>(worker.ExecuteTask);
    }

    private static async Task<ProductOperationLog> ObserveDispositionAsync(WebApplicationFactory<Program> host,
        ProductOperationLogObserver logs, Guid eventId, long attempt, CancellationToken watchdog)
    {
        var execution = PublicationWorkerExecution(host);
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(watchdog);
        var disposition = logs.WaitForAsync(eventId, attempt, observation.Token,
            "OutboxRetryScheduled", "OutboxPublished", "OutboxPersistenceFailure", "OutboxClaimSuperseded");
        try
        {
            var completed = await Task.WhenAny(disposition, execution).WaitAsync(watchdog);
            Assert.True(completed == disposition,
                $"The publication worker stopped before recording a disposition: {execution.Exception?.GetBaseException().GetType().Name ?? execution.Status.ToString()}.");
            return await disposition;
        }
        finally
        {
            await observation.CancelAsync();
        }
    }

    private static async Task<OutboxRow> WaitForRowAsync(NpgsqlConnection connection, Guid eventId,
        Func<OutboxRow, bool> condition, CancellationToken cancellationToken)
    {
        using var polls = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (true)
        {
            var row = Assert.Single(await ReadOutboxAsync(connection, cancellationToken), row => row.EventId == eventId);
            if (condition(row))
            {
                return row;
            }

            await polls.WaitForNextTickAsync(cancellationToken);
        }
    }

    private static async Task MakeEligibleAsync(NpgsqlConnection connection, Guid eventId,
        CancellationToken cancellationToken, bool onlyUnclaimed = false)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE "ProductUpdateOutbox"
            SET "AvailableAt" = clock_timestamp() - interval '1 second'
            WHERE "EventId" = $1 AND "PublishedAt" IS NULL AND (NOT $2 OR "ClaimToken" IS NULL)
            """, connection);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = eventId });
        command.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = onlyUnclaimed });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (!onlyUnclaimed)
        {
            Assert.Equal(1, affected);
        }
    }

    private sealed class ControlledPublisher(bool completeFirstOnCancellation = false) : IProductEventPublisher
    {
        private readonly Channel<PublicationAttempt> attempts = Channel.CreateUnbounded<PublicationAttempt>();
        private readonly ConcurrentQueue<ProductUpdatedEvent> accepted = new();
        private int invocationCount;

        public IReadOnlyCollection<ProductUpdatedEvent> Accepted => accepted.ToArray();

        public async Task PublishAsync(ProductUpdatedEvent productUpdated, CancellationToken cancellationToken)
        {
            var returnAfterCancellation = completeFirstOnCancellation && Interlocked.Increment(ref invocationCount) == 1;
            var attempt = new PublicationAttempt(productUpdated, accepted.Enqueue, cancellationToken,
                Activity.Current?.Context ?? default, Activity.Current?.GetTagItem("messaging.message.id") as string);
            await attempts.Writer.WriteAsync(attempt, cancellationToken);
            bool confirmed;
            try
            {
                confirmed = await attempt.Confirmation.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (returnAfterCancellation && cancellationToken.IsCancellationRequested)
            {
                attempt.Accept();
                return;
            }

            if (!confirmed)
            {
                throw new InvalidOperationException(SensitivePublisherDetails);
            }
        }

        public ValueTask<PublicationAttempt> NextAsync(CancellationToken cancellationToken) =>
            attempts.Reader.ReadAsync(cancellationToken);
    }

    private sealed class PublicationAttempt(ProductUpdatedEvent value, Action<ProductUpdatedEvent> accept,
        CancellationToken cancellationToken, ActivityContext context, string? messageId)
    {
        private readonly TaskCompletionSource<bool> confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int acceptanceRecorded;

        public ProductUpdatedEvent Event => value;
        public ActivityContext Context => context;
        public string? MessageId => messageId;
        public CancellationToken CancellationToken => cancellationToken;
        public Task<bool> Confirmation => confirmation.Task;

        public void Accept()
        {
            if (Interlocked.Exchange(ref acceptanceRecorded, 1) == 0)
            {
                accept(value);
            }
        }

        public void Confirm()
        {
            Accept();
            confirmation.SetResult(true);
        }

        public void Fail() => confirmation.SetResult(false);
    }

}
