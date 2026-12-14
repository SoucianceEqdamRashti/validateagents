namespace Products.Api.Products;

internal sealed record ProductCreationReceipt(Guid IdempotencyKey, int ProductId, string Name, decimal Price);
