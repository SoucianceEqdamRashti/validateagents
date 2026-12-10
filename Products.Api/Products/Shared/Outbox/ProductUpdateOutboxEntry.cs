namespace Products.Api.Products.Events;

internal sealed class ProductUpdateOutboxEntry
{
    public Guid EventId { get; init; }
    public int ProductId { get; init; }
    public long ProductVersion { get; init; }
    public required string Name { get; init; }
    public decimal Price { get; init; }
    public string? RequestTraceParent { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset AvailableAt { get; init; }
    public Guid? ClaimToken { get; init; }
    public long AttemptCount { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
}
