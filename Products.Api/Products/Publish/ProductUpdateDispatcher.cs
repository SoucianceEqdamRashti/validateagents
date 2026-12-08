using System.Diagnostics;
using Npgsql;

namespace Products.Api.Products.Events;

internal sealed class ProductUpdateDispatcher(
    ProductUpdateOutbox outbox,
    IServiceScopeFactory scopes,
    IServiceProviderIsService registrations,
    TimeProvider timeProvider,
    ILogger<ProductUpdateDispatcher> logger) : BackgroundService
{
    internal const string ActivitySourceName = "Products.Api.Products.Publish";
    private static readonly ActivitySource PublicationActivities = new(ActivitySourceName);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PublicationTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!registrations.IsService(typeof(IProductEventPublisher)))
        {
            logger.LogWarning(new EventId(4100, "OutboxWorkerInactive"),
                "Product event publication is inactive because no publisher is registered. Events remain pending.");
            return;
        }

        var preferredKind = ProductEventKind.Update;
        while (!stoppingToken.IsCancellationRequested)
        {
            var claim = await TryClaimAsync(preferredKind, stoppingToken)
                ?? await TryClaimAsync(OtherKind(preferredKind), stoppingToken);
            if (claim is not null)
            {
                preferredKind = OtherKind(claim.Kind);
                using var attemptActivity = StartPublicationActivity(claim);
                try
                {
                    await ProcessAsync(claim, attemptActivity, stoppingToken);
                    continue;
                }
                catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    attemptActivity.SetStatus(ActivityStatusCode.Error);
                    logger.LogWarning(new EventId(4102, "OutboxPersistenceFailure"),
                        "Could not persist the outcome for event {EventId} for product {ProductId}, attempt {Attempt}. A pending event can be reclaimed after lease expiry. Trace {TraceId}.",
                        claim.EventId, claim.ProductId, claim.Attempt, attemptActivity.TraceId.ToHexString());
                }
            }

            await Task.Delay(PollInterval, timeProvider, stoppingToken);
        }
    }

    private async Task<OutboxClaim?> TryClaimAsync(ProductEventKind kind, CancellationToken stoppingToken)
    {
        try
        {
            return await outbox.ClaimAsync(kind, LeaseDuration, stoppingToken);
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            stoppingToken.ThrowIfCancellationRequested();
            logger.LogWarning(new EventId(4101, "OutboxClaimFailure"),
                "Could not claim a pending product event of kind {EventKind}. Claiming will retry.", kind);
            return null;
        }
    }

    private async Task ProcessAsync(OutboxClaim claim, Activity activity, CancellationToken stoppingToken)
    {
        var traceId = activity.TraceId.ToHexString();
        logger.LogDebug(new EventId(4103, "OutboxClaimed"),
            "Claimed event {EventId} for product {ProductId}, attempt {Attempt}. Trace {TraceId}.",
            claim.EventId, claim.ProductId, claim.Attempt, traceId);

        var confirmed = await TryPublishAsync(claim, stoppingToken);
        stoppingToken.ThrowIfCancellationRequested();

        if (confirmed)
        {
            if (await outbox.MarkPublishedAsync(claim, stoppingToken))
            {
                logger.LogInformation(new EventId(4104, "OutboxPublished"),
                    "Published event {EventId} for product {ProductId}, attempt {Attempt}. Trace {TraceId}.",
                    claim.EventId, claim.ProductId, claim.Attempt, traceId);
                return;
            }
        }
        else
        {
            activity.SetStatus(ActivityStatusCode.Error);
            if (await outbox.RescheduleAsync(claim, RetryDelay, stoppingToken))
            {
                logger.LogWarning(new EventId(4105, "OutboxRetryScheduled"),
                    "Publication was unconfirmed for event {EventId} for product {ProductId}, attempt {Attempt}. Retry scheduled. Trace {TraceId}.",
                    claim.EventId, claim.ProductId, claim.Attempt, traceId);
                return;
            }
        }

        logger.LogInformation(new EventId(4106, "OutboxClaimSuperseded"),
            "Discarded the outcome of a superseded claim for event {EventId} for product {ProductId}, attempt {Attempt}. Trace {TraceId}.",
            claim.EventId, claim.ProductId, claim.Attempt, traceId);
    }

    private static ProductEventKind OtherKind(ProductEventKind kind) => kind == ProductEventKind.Update
        ? ProductEventKind.Deletion
        : ProductEventKind.Update;

    private static Activity StartPublicationActivity(OutboxClaim claim)
    {
        var operation = claim.Kind == ProductEventKind.Deletion ? "Publish product deletion" : "Publish product update";
        var hasParent = ActivityContext.TryParse(claim.RequestTraceParent, traceState: null, isRemote: true, out var parent);
        var activity = PublicationActivities.StartActivity(operation, ActivityKind.Producer, parent);
        if (activity is null)
        {
            activity = new Activity(operation).SetIdFormat(ActivityIdFormat.W3C);
            if (hasParent)
            {
                activity.SetParentId(parent.TraceId, parent.SpanId, parent.TraceFlags);
            }
            activity.Start();
        }
        return activity
            .SetTag("messaging.message.id", claim.EventId.ToString())
            .SetTag("product.id", claim.ProductId)
            .SetTag("product.outbox.attempt", claim.Attempt);
    }

    private async Task<bool> TryPublishAsync(OutboxClaim claim, CancellationToken stoppingToken)
    {
        using var publicationDeadline = new CancellationTokenSource(PublicationTimeout, timeProvider);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, publicationDeadline.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var publisher = scope.ServiceProvider.GetRequiredService<IProductEventPublisher>();
            await claim.PublishAsync(publisher, timeout.Token);
            return !timeout.IsCancellationRequested;
        }
        catch (Exception)
        {
            // The adapter may have accepted the event before it failed to confirm publication.
            return false;
        }
    }
}
