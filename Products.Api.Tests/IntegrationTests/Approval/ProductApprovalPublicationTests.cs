using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Products.Api.Products.Events;
using Xunit;
using static ProductOutboxRows;
using static Products.Api.Tests.IntegrationTests.Approval.ApprovalTestConfiguration;

public sealed partial class ProductOutboxTests
{
    [Fact]
    [Trait("Obligation", "PROD-08-PUBLICATION")]
    [Trait("Obligation", "PROD-08-AUDIT")]
    public async Task Given_an_unconfirmed_approval_event_When_the_host_restarts_Then_the_same_event_and_trace_are_recovered()
    {
        using var schedule = StartSchedule(TestContext.Current.CancellationToken);
        var ct = schedule.Token;
        using var initialLogs = new ProductOperationLogObserver();
        using var recoveryLogs = new ProductOperationLogObserver();
        var initialPublisher = new ControlledPublisher();
        var clock = new DispatchTestClock();
        var submitterKey = NewKey();
        var approverKey = NewKey();
        const string productName = "Review synthetic-private-catalogue-name";
        const decimal price = 73.11m;
        var approverDigest = Digest(approverKey);
        var submitterDigest = Digest(submitterKey);
        await using var inspector = await OpenDatabaseAsync(ct);

        OutboxRow committed;
        PublicationAttempt originalAttempt;
        ProductOperationLog approvalLog;
        await using (var original = CreateApprovalPublisherFactory(initialPublisher, clock, initialLogs,
            submitterDigest, approverDigest))
        using (var maker = Client(original, submitterKey))
        using (var reviewer = Client(original, approverKey))
        {
            await clock.WaitForTimerAsync(IdlePoll, ct);
            using var submitted = await maker.PostAsJsonAsync("/api/products", new { name = productName, price }, ct);
            Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
            var data = await submitted.Content.ReadFromJsonAsync<JsonElement>(ct);
            var id = data.GetProperty("productId").GetInt32();
            var submissionId = data.GetProperty("submissionId").GetGuid();
            Assert.Empty(await ReadOutboxAsync(inspector, ct));

            var decisionTime = clock.GetUtcNow();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/products/{id}/approvals/{submissionId}/approve");
            request.Headers.Add("traceparent", UpdateTraceParent);
            using var approved = await reviewer.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            var decision = await approved.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(Approver, decision.GetProperty("decidedBy").GetString());
            Assert.Equal(decisionTime, decision.GetProperty("decidedAt").GetDateTimeOffset());

            committed = Assert.Single(await ReadOutboxAsync(inspector, ct));
            Assert.Equal((id, productName, price), (committed.ProductId, committed.Name, committed.Price));
            approvalLog = Assert.Single(initialLogs.Snapshot, log => log.Name == "ProductApprovalDecided");
            Assert.Equal(id, Assert.IsType<int>(approvalLog.Fields["ProductId"]));
            Assert.Equal(submissionId, Assert.IsType<Guid>(approvalLog.Fields["SubmissionId"]));
            Assert.Equal(committed.EventId, Assert.IsType<Guid>(approvalLog.Fields["EventId"]));
            Assert.Equal(UpdateTraceId, approvalLog.Context.TraceId.ToHexString());
            Assert.Equal(UpdateTraceId, Assert.IsType<string>(approvalLog.Fields["TraceId"]));

            clock.Advance(IdlePoll);
            await clock.WaitForTimerAsync(PublishDeadline, ct);
            originalAttempt = await initialPublisher.NextAsync(ct);
            Assert.Equal(new ProductUpdatedEvent(committed.EventId, id, committed.ProductVersion, productName, price),
                originalAttempt.Event);
            Assert.Equal(committed.EventId.ToString(), originalAttempt.MessageId);
            var firstClaim = Assert.Single(await ReadOutboxAsync(inspector, ct));
            Assert.Equal(1, firstClaim.AttemptCount);
            Assert.NotNull(firstClaim.ClaimToken);
            Assert.Null(firstClaim.PublishedAt);
            originalAttempt.Fail();
            var retry = await initialLogs.WaitForAsync(committed.EventId, 1, ct,
                "OutboxRetryScheduled", "OutboxPublished", "OutboxPersistenceFailure", "OutboxClaimSuperseded");
            Assert.Equal("OutboxRetryScheduled", retry.Name);
            Assert.Equal(approvalLog.Context.SpanId, retry.ParentSpan);
            Assert.Equal(approvalLog.Context.TraceId, retry.Context.TraceId);
        }

        var pending = Assert.Single(await ReadOutboxAsync(inspector, ct));
        Assert.Equal(1, pending.AttemptCount);
        Assert.Null(pending.ClaimToken);
        Assert.Null(pending.PublishedAt);
        // PostgreSQL owns eligibility, so move only this isolated case's durable timestamp.
        await MakeEligibleAsync(inspector, pending.EventId, ct);

        var recoveredPublisher = new ControlledPublisher();
        var recoveryClock = new DispatchTestClock();
        await using var restarted = CreateApprovalPublisherFactory(recoveredPublisher, recoveryClock, recoveryLogs, submitterDigest, approverDigest);
        using var restartedReviewer = Client(restarted, approverKey);
        await recoveryClock.WaitForTimerAsync(PublishDeadline, ct);
        var recovered = await recoveredPublisher.NextAsync(ct);
        Assert.Equal(originalAttempt.Event, recovered.Event);
        Assert.Equal(originalAttempt.MessageId, recovered.MessageId);
        Assert.Equal(originalAttempt.Context.TraceId, recovered.Context.TraceId);
        Assert.NotEqual(originalAttempt.Context.SpanId, recovered.Context.SpanId);
        var claimed = Assert.Single(await ReadOutboxAsync(inspector, ct));
        Assert.Equal(2, claimed.AttemptCount);
        Assert.NotNull(claimed.ClaimToken);
        Assert.Null(claimed.PublishedAt);
        recovered.Confirm();

        var published = await recoveryLogs.WaitForAsync(committed.EventId, 2, ct,
            "OutboxPublished", "OutboxRetryScheduled", "OutboxPersistenceFailure", "OutboxClaimSuperseded");
        Assert.Equal("OutboxPublished", published.Name);
        Assert.Equal(approvalLog.Context.SpanId, published.ParentSpan);
        Assert.Equal(approvalLog.Context.TraceId, published.Context.TraceId);
        var persisted = Assert.Single(await ReadOutboxAsync(inspector, ct));
        Assert.Equal(committed.EventId, persisted.EventId);
        Assert.Equal(committed.OccurredAt, persisted.OccurredAt);
        Assert.Equal(2, persisted.AttemptCount);
        Assert.NotNull(persisted.PublishedAt);
        Assert.Null(persisted.ClaimToken);

        Assert.All(initialLogs.Snapshot.Concat(recoveryLogs.Snapshot), log =>
        {
            Assert.Null(log.Exception);
            foreach (var value in log.Fields.Values.Select(value => value?.ToString() ?? "").Append(log.Message))
            {
                Assert.DoesNotContain(productName, value, StringComparison.Ordinal);
                Assert.DoesNotContain(SensitivePublisherDetails, value, StringComparison.Ordinal);
                Assert.DoesNotContain(submitterKey, value, StringComparison.Ordinal);
                Assert.DoesNotContain(approverKey, value, StringComparison.Ordinal);
            }
        });
    }

    private WebApplicationFactory<Program> CreateApprovalPublisherFactory(ControlledPublisher publisher, TimeProvider clock,
        ProductOperationLogObserver logs, string submitterDigest, string approverDigest) =>
        CreateFactory(DigestsFor("a"), logs.Configure, customize: builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => AddPolicy(configuration, submitterDigest, approverDigest));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IProductEventPublisher>(publisher);
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            });
        });
}
