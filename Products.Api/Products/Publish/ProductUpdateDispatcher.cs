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
                "Product update publication is inactive because no publisher is registered. Events remain pending.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            OutboxClaim? claim = null;
            Activity? attemptActivity = null;
            try
            {
                claim = await outbox.ClaimAsync(LeaseDuration, stoppingToken);
                if (claim is not null)
                {
                    attemptActivity = StartPublicationActivity(claim);
                    await ProcessAsync(claim, attemptActivity, stoppingToken);
                    continue;
                }
            }
            catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
            {
                stoppingToken.ThrowIfCancellationRequested();
                if (claim is null)
                {
                    logger.LogWarning(new EventId(4101, "OutboxClaimFailure"),
                        "Could not claim a pending product update event. Claiming will retry.");
                }
                else
                {
                    attemptActivity?.SetStatus(ActivityStatusCode.Error);
                    logger.LogWarning(new EventId(4102, "OutboxPersistenceFailure"),
                        "Could not persist the outcome for event {EventId} for product {ProductId}, attempt {Attempt}. A pending event can be reclaimed after lease expiry. Trace {TraceId}.",
                        claim.Event.EventId, claim.Event.ProductId, claim.Attempt,
                        attemptActivity?.TraceId.ToHexString());
                }
            }
            finally
            {
                attemptActivity?.Dispose();
            }

            await Task.Delay(PollInterval, timeProvider, stoppingToken);
        }
    }

    private async Task ProcessAsync(OutboxClaim claim, Activity activity, CancellationToken stoppingToken)
    {
        var product = claim.Event;
        var traceId = activity.TraceId.ToHexString();
        logger.LogDebug(new EventId(4103, "OutboxClaimed"),
            "Claimed event {EventId} for product {ProductId}, attempt {Attempt}. Trace {TraceId}.",
            product.EventId, product.ProductId, claim.Attempt, traceId);

        var confirmed = await TryPublishAsync(product, stoppingToken);
        stoppingToken.ThrowIfCancellationRequested();

        if (confirmed)
        {
            if (await outbox.MarkPublishedAsync(claim, stoppingToken))
            {
                logger.LogInformation(new EventId(4104, "OutboxPublished"),
                    "Published event {EventId} for product {ProductId}, attempt {Attempt}. Trace {TraceId}.",
                    product.EventId, product.ProductId, claim.Attempt, traceId);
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
                    product.EventId, product.ProductId, claim.Attempt, traceId);
                return;
            }
        }

        logger.LogInformation(new EventId(4106, "OutboxClaimSuperseded"),
            "Discarded the outcome of a superseded claim for event {EventId} for product {ProductId}, attempt {Attempt}. Trace {TraceId}.",
            product.EventId, product.ProductId, claim.Attempt, traceId);
    }

    private static Activity StartPublicationActivity(OutboxClaim claim)
    {
        const string operation = "Publish product update";
        var activity = PublicationActivities.StartActivity(operation, ActivityKind.Producer)
            ?? new Activity(operation).SetIdFormat(ActivityIdFormat.W3C).Start();
        return activity
            .SetTag("messaging.message.id", claim.Event.EventId.ToString())
            .SetTag("product.id", claim.Event.ProductId)
            .SetTag("product.outbox.attempt", claim.Attempt);
    }

    private async Task<bool> TryPublishAsync(ProductUpdatedEvent productUpdated, CancellationToken stoppingToken)
    {
        using var publicationDeadline = new CancellationTokenSource(PublicationTimeout, timeProvider);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, publicationDeadline.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var publisher = scope.ServiceProvider.GetRequiredService<IProductEventPublisher>();
            await publisher.PublishAsync(productUpdated, timeout.Token);
            return !timeout.IsCancellationRequested;
        }
        catch (Exception)
        {
            // The adapter may have accepted the event before it failed to confirm publication.
            return false;
        }
    }
}
