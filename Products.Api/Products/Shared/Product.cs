namespace Products.Api.Products;

internal sealed class Product
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public decimal Price { get; set; }
    public long Version { get; set; }
    public Guid? LatestApprovalId { get; set; }
    public bool IsPendingCreation { get; set; }
}
