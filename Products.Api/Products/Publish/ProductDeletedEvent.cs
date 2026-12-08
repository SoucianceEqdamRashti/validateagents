namespace Products.Api.Products.Events;

/// <summary>The immutable identity and occurrence of a successfully deleted product version.</summary>
public sealed record ProductDeletedEvent(Guid EventId, int ProductId, long ProductVersion, DateTimeOffset OccurredAt);
