using System.ComponentModel.DataAnnotations;

namespace Products.Api.Products;

/// <summary>The name and price of a new product.</summary>
public sealed record CreateProductRequest
{
    [Required, StringLength(200)]
    public required string Name { get; init; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335", ParseLimitsInInvariantCulture = true)]
    public required decimal Price { get; init; }
}

/// <summary>The replacement name and price of an existing product.</summary>
public sealed record UpdateProductRequest
{
    [Required, StringLength(200)]
    public required string Name { get; init; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335", ParseLimitsInInvariantCulture = true)]
    public required decimal Price { get; init; }
}

/// <summary>A saved product and its generated identifier.</summary>
public sealed record ProductResponse(int Id, string Name, decimal Price);
