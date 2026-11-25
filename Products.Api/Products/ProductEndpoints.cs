using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Products.Api.Authentication;

namespace Products.Api.Products;

internal static class ProductEndpoints
{
    public static void MapProducts(this WebApplication app)
    {
        var products = app.MapGroup("/api/products")
            .WithTags("Products")
            .RequireAuthorization(ApiKeyAuthentication.Scheme)
            .AddOpenApiOperationTransformer(ApiKeyAuthentication.DocumentRequirement);

        products.MapPost("", CreateProduct)
            .WithName(nameof(CreateProduct))
            .WithSummary("Create a product")
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesValidationProblem();

        products.MapGet("/{id:int}", GetProductById)
            .WithName(nameof(GetProductById))
            .WithSummary("Get a product by ID")
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<CreatedAtRoute<ProductResponse>> CreateProduct(
        CreateProductRequest request, ProductsDbContext database, CancellationToken cancellationToken)
    {
        var product = new Product { Name = request.Name.Trim(), Price = request.Price };
        database.Products.Add(product);
        await database.SaveChangesAsync(cancellationToken);

        var response = new ProductResponse(product.Id, product.Name, product.Price);
        return TypedResults.CreatedAtRoute(response, nameof(GetProductById), new { id = product.Id });
    }

    private static async Task<Results<Ok<ProductResponse>, NotFound>> GetProductById(
        int id, ProductsDbContext database, CancellationToken cancellationToken)
    {
        var product = await database.Products.AsNoTracking()
            .Where(product => product.Id == id)
            .Select(product => new ProductResponse(product.Id, product.Name, product.Price))
            .SingleOrDefaultAsync(cancellationToken);

        return product is null ? TypedResults.NotFound() : TypedResults.Ok(product);
    }
}
