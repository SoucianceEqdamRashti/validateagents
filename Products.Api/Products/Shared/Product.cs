namespace Products.Api.Products;

internal sealed class Product
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public decimal Price { get; init; }
    public long Version { get; init; }
}
