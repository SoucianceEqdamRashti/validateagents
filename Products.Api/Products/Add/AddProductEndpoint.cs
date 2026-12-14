using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Npgsql;
using Products.Api.Authentication;

namespace Products.Api.Products;

internal static class AddProductEndpoint
{
    private const string IdempotencyHeader = "Idempotency-Key";

    internal static void MapAddProduct(this RouteGroupBuilder products)
    {
        products.MapPost("", CreateProduct)
            .WithName(nameof(CreateProduct))
            .WithSummary("Create a product")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = IdempotencyHeader,
                    In = ParameterLocation.Header,
                    Description = "A lowercase UUID v4 for immediate creation. Reuse it to retrieve the original result.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }
                });
                return Task.CompletedTask;
            });
    }

    private static async Task<Results<CreatedAtRoute<ProductResponse>, AcceptedAtRoute<ApprovalStatusResponse>,
        ForbidHttpResult, ValidationProblem, ProblemHttpResult>> CreateProduct(
        CreateProductRequest request, ClaimsPrincipal caller, HttpContext http, ProductsDbContext database,
        IOptions<ApprovalEligibility> eligibility, ProductApprovalWorkflow workflow, ILogger<CreateProductRequest> logger,
        CancellationToken cancellationToken)
    {
        if (UpdateProductRequest.ContainsNul(request.Name))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.Name)] = ["The name cannot contain a NUL character."]
            });
        }

        var name = request.Name.Trim();
        Guid? key = null;
        if (http.Request.Headers.TryGetValue(IdempotencyHeader, out var values))
        {
            if (values is not [var value] || !Guid.TryParseExact(value, "D", out var parsed) ||
                value != parsed.ToString("D") || value[14] != '4' || value[19] is not ('8' or '9' or 'a' or 'b'))
            {
                return InvalidKey("Supply exactly one lowercase UUID v4.");
            }

            key = parsed;
            var receipt = await database.ProductCreationReceipts.AsNoTracking()
                .SingleOrDefaultAsync(receipt => receipt.IdempotencyKey == parsed, cancellationToken);
            if (receipt is not null)
            {
                return Replay(receipt, name, request.Price);
            }
        }

        if (eligibility.Value.RequiresApproval(name))
        {
            var actor = ApiKeyAuthentication.GetActorId(caller);
            if (actor is null)
            {
                return TypedResults.Forbid(authenticationSchemes: [ApiKeyAuthentication.Scheme]);
            }

            if (key.HasValue)
            {
                return InvalidKey("The idempotency key applies only to immediate creation.");
            }

            http.Response.Headers.CacheControl = "no-store";
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            var reserved = new Product { Name = string.Empty, IsPendingCreation = true };
            database.Products.Add(reserved);
            await database.SaveChangesAsync(cancellationToken);
            var submission = await workflow.StageAsync(reserved, name, request.Price, actor, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return workflow.Submitted(submission);
        }

        var product = new Product { Name = name, Price = request.Price };
        if (key is { } idempotencyKey)
        {
            try
            {
                await SaveKeyedProduct(database, product, idempotencyKey, cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: ProductsDbContext.ProductCreationReceiptPrimaryKey
            })
            {
                var winner = await database.ProductCreationReceipts.AsNoTracking()
                    .SingleAsync(receipt => receipt.IdempotencyKey == idempotencyKey, cancellationToken);
                return Replay(winner, name, request.Price);
            }
        }
        else
        {
            database.Products.Add(product);
            await database.SaveChangesAsync(cancellationToken);
        }

        logger.LogInformation(new EventId(4000, "ProductCreated"),
            "Created product {ProductId}. Trace {TraceId}.", product.Id, Activity.Current?.TraceId.ToHexString());
        return Created(product.Id, product.Name, product.Price);
    }

    private static async Task SaveKeyedProduct(
        ProductsDbContext database, Product product, Guid key, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        database.Products.Add(product);
        await database.SaveChangesAsync(cancellationToken);
        database.ProductCreationReceipts.Add(new ProductCreationReceipt(key, product.Id, product.Name, product.Price));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static Results<CreatedAtRoute<ProductResponse>, AcceptedAtRoute<ApprovalStatusResponse>,
        ForbidHttpResult, ValidationProblem, ProblemHttpResult> Replay(
        ProductCreationReceipt receipt, string name, decimal price)
    {
        if (receipt.Name == name && receipt.Price == price)
        {
            return Created(receipt.ProductId, receipt.Name, receipt.Price);
        }

        return TypedResults.Problem(title: "Idempotency key conflict", statusCode: StatusCodes.Status409Conflict);
    }

    private static CreatedAtRoute<ProductResponse> Created(int id, string name, decimal price) =>
        TypedResults.CreatedAtRoute(new ProductResponse(id, name, price), GetProductEndpoint.RouteName, new { id });

    private static ValidationProblem InvalidKey(string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [IdempotencyHeader] = [message] });
}

/// <summary>The name and price of a new product.</summary>
public sealed record CreateProductRequest
{
    [Required, StringLength(200)]
    public required string Name { get; init; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335", ParseLimitsInInvariantCulture = true)]
    public required decimal Price { get; init; }
}
