namespace Products.Api.Products.Events;

internal sealed class ProductDeletionOutboxEntry
{
    public Guid EventId { get; init; }
    public int ProductId { get; init; }
    public long ProductVersion { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public string? RequestTraceParent { get; init; }
    public DateTimeOffset AvailableAt { get; init; }
    public Guid? ClaimToken { get; init; }
    public long AttemptCount { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
}
