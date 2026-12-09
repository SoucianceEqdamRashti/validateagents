namespace Products.Api.Products.Events;

/// <summary>An immutable snapshot of the resulting state of a successfully updated product.</summary>
public sealed record ProductUpdatedEvent(Guid EventId, int ProductId, long ProductVersion, string Name, decimal Price);

/// <summary>Publishes durable product events to a downstream transport.</summary>
public interface IProductEventPublisher
{
    /// <summary>
    /// Completes successfully after positive publication confirmation. Throws on a failed or uncertain
    /// outcome and honors cancellation. A later attempt may deliver the same event ID again.
    /// </summary>
    Task PublishAsync(ProductUpdatedEvent productUpdated, CancellationToken cancellationToken);

    /// <summary>
    /// Confirms a deletion. Adapters that only support updates leave deletions pending.
    /// </summary>
    Task PublishAsync(ProductDeletedEvent productDeleted, CancellationToken cancellationToken) =>
        Task.FromException(new NotSupportedException("This publisher does not support product deletion events."));
}
