using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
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
            .ProducesProblem(StatusCodes.Status404NotFound)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                if (operation.Responses?["200"] is not OpenApiResponse response)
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

        products.MapPut("/{id:int}", UpdateProduct)
            .WithName(nameof(UpdateProduct))
            .WithSummary("Update a product using its current ETag")
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = HeaderNames.IfMatch,
                    In = ParameterLocation.Header,
                    Required = true,
                    Description = "One or more entity tags. At least one strong tag must match the current product. Wildcards are rejected.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                });
                return Task.CompletedTask;
            });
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
        int id, HttpResponse response, ProductsDbContext database, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        var product = await database.Products.AsNoTracking()
            .Where(product => product.Id == id)
            .Select(product => new { product.Id, product.Name, product.Price, product.Version })
            .SingleOrDefaultAsync(cancellationToken);

        if (product is null)
        {
            return TypedResults.NotFound();
        }

        response.GetTypedHeaders().ETag = ProductPreconditions.CreateTag(product.Id, product.Version);
        return TypedResults.Ok(new ProductResponse(product.Id, product.Name, product.Price));
    }

    private static async Task<Results<NoContent, NotFound, ValidationProblem, ProblemHttpResult>> UpdateProduct(
        int id, UpdateProductRequest request, HttpRequest httpRequest, ProductsDbContext database,
        CancellationToken cancellationToken)
    {
        if (request.Name.Contains('\0'))
        {
            return ValidationError(nameof(request.Name), "The name cannot contain a NUL character.");
        }

        var target = database.Products.Where(product => product.Id == id);
        var version = await target.Select(product => (long?)product.Version)
            .SingleOrDefaultAsync(cancellationToken);
        if (version is null)
        {
            return TypedResults.NotFound();
        }

        if (!httpRequest.Headers.TryGetValue(HeaderNames.IfMatch, out var ifMatch))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status428PreconditionRequired,
                detail: "Supply the product ETag in the If-Match header.");
        }

        var currentTag = ProductPreconditions.CreateTag(id, version.Value);
        if (!ProductPreconditions.TryMatchTags(ifMatch, currentTag.Tag.AsSpan(), out var matches))
        {
            return ValidationError(HeaderNames.IfMatch, "Supply valid entity tags without a wildcard.");
        }

        if (!matches)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status412PreconditionFailed);
        }

        var name = request.Name.Trim();
        var updated = await target.Where(product => product.Version == version.Value)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(product => product.Name, name)
                .SetProperty(product => product.Price, request.Price)
                .SetProperty(product => product.Version, product => product.Version + 1), cancellationToken);

        return updated == 1
            ? TypedResults.NoContent()
            : TypedResults.Problem(statusCode: StatusCodes.Status412PreconditionFailed);
    }

    private static ValidationProblem ValidationError(string key, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
}
