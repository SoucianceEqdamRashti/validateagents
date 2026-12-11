using System.ComponentModel.DataAnnotations;

namespace Products.Api.Products;

/// <summary>The replacement name and price of an existing product.</summary>
public sealed record UpdateProductRequest
{
    internal static bool ContainsNul(string name) => name.Contains('\0');

    [Required, StringLength(200)]
    public required string Name { get; init; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335", ParseLimitsInInvariantCulture = true)]
    public required decimal Price { get; init; }
}
