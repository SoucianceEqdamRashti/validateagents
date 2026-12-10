using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Products.Api.Products.Events;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductOutboxTests
{
    [Fact]
    [Trait("Obligation", "PROD-07-RECOVERY")]
    [Trait("Obligation", "PROD-07-DIAGNOSTICS")]
    public async Task Bulk_events_retry_across_restart_with_original_identities_and_request_trace()
    {
        using var schedule = StartSchedule(TestContext.Current.CancellationToken);
        var ct = schedule.Token;
        using var requestLogs = new ProductOperationLogObserver();
        using var recoveryLogs = new ProductOperationLogObserver();
        var initialPublisher = new ControlledPublisher();
        var clock = new DispatchTestClock();
        var failed = new Dictionary<Guid, PublicationAttempt>();
        await using var inspector = await OpenDatabaseAsync(ct);

        await using (var original = CreatePublisherFactory(initialPublisher, requestLogs, clock))
        using (var client = CreateAuthenticatedClient(original))
        {
            var first = await SeedProductAsync(inspector, ct);
            var second = await SeedProductAsync(inspector, ct);
            var firstTag = await ReadTagAsync(client, first.Id, ct);
            var secondTag = await ReadTagAsync(client, second.Id, ct);
            await clock.WaitForTimerAsync(IdlePoll, ct);
            using var request = new HttpRequestMessage(HttpMethod.Put, "/api/products/bulk")
            {
                Content = JsonContent.Create(new
                {
                    updates = new[]
                    {
                        new { id = first.Id, expectedVersion = firstTag, name = SensitiveProductName, price = 73.11m },
                        new { id = second.Id, expectedVersion = secondTag, name = SensitiveProductName, price = 19.25m }
                    }
                })
            };
            request.Headers.Add("traceparent", UpdateTraceParent);
            using var response = await client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var committedRows = await ReadOutboxAsync(inspector, ct);
            Assert.Equal(new[] { first.Id, second.Id }, committedRows.Select(row => row.ProductId));
            Assert.All(committedRows, row => Assert.Null(row.PublishedAt));
            clock.Advance(IdlePoll);
            foreach (var _ in committedRows)
            {
                var attempt = await initialPublisher.NextAsync(ct);
                await clock.WaitForTimerAsync(PublishDeadline, ct);
                failed.Add(attempt.Event.EventId, attempt);
                attempt.Fail();
                await requestLogs.WaitForAsync(attempt.Event.EventId, 1, ct, "OutboxRetryScheduled");
            }
            await clock.WaitForTimerAsync(IdlePoll, ct);
        }

        var pending = await ReadOutboxAsync(inspector, ct);
        Assert.Equal(2, pending.Count);
        foreach (var row in pending)
        {
            Assert.Equal(1, row.AttemptCount);
            Assert.Null(row.PublishedAt);
            Assert.Null(row.ClaimToken);
            await MakeEligibleAsync(inspector, row.EventId, ct);
        }

        var recoveredPublisher = new ControlledPublisher();
        await using var recovery = CreatePublisherFactory(recoveredPublisher, recoveryLogs);
        using var restartedClient = CreateAuthenticatedClient(recovery);
        var seen = new HashSet<Guid>();
        foreach (var _ in pending)
        {
            var attempt = await recoveredPublisher.NextAsync(ct);
            Assert.True(seen.Add(attempt.Event.EventId));
            var stored = Assert.Single(pending, row => row.EventId == attempt.Event.EventId);
            Assert.Equal(new ProductUpdatedEvent(stored.EventId, stored.ProductId, stored.ProductVersion,
                stored.Name, stored.Price), attempt.Event);
            var initial = failed[stored.EventId];
            Assert.Equal(initial.Event, attempt.Event);
            Assert.Equal(stored.EventId.ToString(), initial.MessageId);
            Assert.Equal(stored.EventId.ToString(), attempt.MessageId);
            Assert.NotEqual(initial.Context.SpanId, attempt.Context.SpanId);
            Assert.Equal(UpdateTraceId, initial.Context.TraceId.ToHexString());
            Assert.Equal(UpdateTraceId, attempt.Context.TraceId.ToHexString());
            var commit = Assert.Single(requestLogs.Snapshot, log => log.Name == "ProductUpdateCommitted" &&
                log.Fields.TryGetValue("EventId", out var id) && Equals(id, stored.EventId));
            var originalAttempt = await requestLogs.WaitForAsync(stored.EventId, 1, ct, "OutboxRetryScheduled");
            Assert.Equal(stored.ProductId, Assert.IsType<int>(commit.Fields["ProductId"]));
            Assert.Equal(stored.ProductVersion, Assert.IsType<long>(commit.Fields["ProductVersion"]));
            Assert.Equal(UpdateTraceId, Assert.IsType<string>(commit.Fields["TraceId"]));
            await using var trace = new NpgsqlCommand(
                """SELECT "RequestTraceParent" FROM "ProductUpdateOutbox" WHERE "EventId" = $1""", inspector);
            trace.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = stored.EventId });
            Assert.Equal($"00-{commit.Context.TraceId}-{commit.Context.SpanId}-01",
                Assert.IsType<string>(await trace.ExecuteScalarAsync(ct)));
            Assert.Equal(commit.Context.SpanId, originalAttempt.ParentSpan);

            attempt.Confirm();
            var published = await recoveryLogs.WaitForAsync(stored.EventId, 2, ct, "OutboxPublished");
            Assert.Equal(commit.Context.SpanId, published.ParentSpan);
            Assert.Equal(UpdateTraceId, Assert.IsType<string>(published.Fields["TraceId"]));
            Assert.Equal(stored.ProductId, Assert.IsType<int>(published.Fields["ProductId"]));
            var persisted = await WaitForRowAsync(inspector, stored.EventId, row => row.PublishedAt is not null, ct);
            Assert.Equal(2, persisted.AttemptCount);
            Assert.Null(persisted.ClaimToken);
            Assert.Equal(stored.OccurredAt, persisted.OccurredAt);
        }

        var batchCommit = Assert.Single(requestLogs.Snapshot, log => log.Name == "BulkProductUpdateCommitted");
        Assert.Equal(2, Assert.IsType<int>(batchCommit.Fields["ProductCount"]));
        Assert.Equal(UpdateTraceId, Assert.IsType<string>(batchCommit.Fields["TraceId"]));
        Assert.All(requestLogs.Snapshot.Concat(recoveryLogs.Snapshot), log =>
        {
            Assert.Null(log.Exception);
            foreach (var value in log.Fields.Values.Select(value => value?.ToString() ?? "").Append(log.Message))
            {
                Assert.DoesNotContain(SensitiveProductName, value, StringComparison.Ordinal);
                Assert.DoesNotContain(SensitivePublisherDetails, value, StringComparison.Ordinal);
                Assert.DoesNotContain(ApiKey, value, StringComparison.Ordinal);
            }
        });
    }
}
