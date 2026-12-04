namespace Products.Api.Products;

/// <summary>A saved product and its generated identifier.</summary>
public sealed record ProductResponse(int Id, string Name, decimal Price);
