using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Products.Api.Products;

internal static class AddProductEndpoint
{
    internal static void MapAddProduct(this RouteGroupBuilder products)
    {
        products.MapPost("", CreateProduct)
            .WithName(nameof(CreateProduct))
            .WithSummary("Create a product")
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesValidationProblem();
    }

    private static async Task<CreatedAtRoute<ProductResponse>> CreateProduct(
        CreateProductRequest request, ProductsDbContext database, ILogger<CreateProductRequest> logger,
        CancellationToken cancellationToken)
    {
        var product = new Product { Name = request.Name.Trim(), Price = request.Price };
        database.Products.Add(product);
        await database.SaveChangesAsync(cancellationToken);

        logger.LogInformation(new EventId(4000, "ProductCreated"),
            "Created product {ProductId}. Trace {TraceId}.", product.Id, Activity.Current?.TraceId.ToHexString());
        var response = new ProductResponse(product.Id, product.Name, product.Price);
        return TypedResults.CreatedAtRoute(response, GetProductEndpoint.RouteName, new { id = product.Id });
    }
}

/// <summary>The name and price of a new product.</summary>
public sealed record CreateProductRequest
{
    [Required, StringLength(200)]
    public required string Name { get; init; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335", ParseLimitsInInvariantCulture = true)]
    public required decimal Price { get; init; }
}
