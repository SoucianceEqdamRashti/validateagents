using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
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
            .AddOpenApiOperationTransformer(AddEntityTagHeader);

        products.MapMethods("/{id:int}", [HttpMethods.Head], HeadProductById)
            .WithName(nameof(HeadProductById))
            .WithSummary("Check product availability and read its ETag")
            .WithMetadata(new SkipStatusCodePagesAttribute())
            .Produces(StatusCodes.Status401Unauthorized)
            .AddOpenApiOperationTransformer(AddEntityTagHeader);
    }

    private static Task AddEntityTagHeader(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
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
    }

    private static async Task<Results<Ok, NotFound>> HeadProductById(
        int id, HttpResponse response, ProductsDbContext database, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        var version = await VisibleProductById(database, id)
            .Select(product => (long?)product.Version)
            .SingleOrDefaultAsync(cancellationToken);

        if (version is null)
        {
            return TypedResults.NotFound();
        }

        response.GetTypedHeaders().ETag = ProductEntityTag.Create(id, version.Value);
        return TypedResults.Ok();
    }

    private static IQueryable<Product> VisibleProductById(ProductsDbContext database, int id)
        => database.Products.AsNoTracking().Where(product => product.Id == id && !product.IsPendingCreation);

    private static async Task<Results<Ok<ProductResponse>, NotFound>> GetProductById(
        int id, HttpResponse response, ProductsDbContext database, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        var product = await VisibleProductById(database, id)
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
