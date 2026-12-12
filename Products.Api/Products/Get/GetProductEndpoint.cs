using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;

namespace Products.Api.Products;

internal static class GetProductEndpoint
{
    internal const string RouteName = nameof(GetProductById);

    internal static void MapGetProduct(this RouteGroupBuilder products)
    {
        products.MapGet("/{id:int}", GetProductById)
            .WithName(RouteName)
            .WithSummary("Get a product by ID")
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                if (operation.Responses?["200"] is OpenApiResponse response)
                {
                    response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    response.Headers[HeaderNames.ETag] = new OpenApiHeader
                    {
                        Description = "Strong validator for this product version.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                    };
                }

                return Task.CompletedTask;
            });
    }

    private static async Task<Results<Ok<ProductResponse>, NotFound>> GetProductById(
        int id, HttpResponse response, ProductsDbContext database, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        var product = await database.Products.AsNoTracking()
            .Where(product => product.Id == id && !product.IsPendingCreation)
            .Select(product => new { product.Id, product.Name, product.Price, product.Version })
            .SingleOrDefaultAsync(cancellationToken);

        if (product is null)
        {
            return TypedResults.NotFound();
        }

        response.GetTypedHeaders().ETag = ProductEntityTag.Create(product.Id, product.Version);
        return TypedResults.Ok(new ProductResponse(product.Id, product.Name, product.Price));
    }
}
