using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Products.Api.Authentication;

namespace Products.Api.Products;

internal static class AddProductEndpoint
{
    internal static void MapAddProduct(this RouteGroupBuilder products)
    {
        products.MapPost("", CreateProduct)
            .WithName(nameof(CreateProduct))
            .WithSummary("Create a product")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .ProducesValidationProblem();
    }

    private static async Task<Results<CreatedAtRoute<ProductResponse>, AcceptedAtRoute<ApprovalStatusResponse>,
        ForbidHttpResult, ValidationProblem>> CreateProduct(
        CreateProductRequest request, ClaimsPrincipal caller, HttpResponse httpResponse, ProductsDbContext database,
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
        if (eligibility.Value.RequiresApproval(name))
        {
            var actor = ApiKeyAuthentication.GetActorId(caller);
            if (actor is null)
            {
                return TypedResults.Forbid(authenticationSchemes: [ApiKeyAuthentication.Scheme]);
            }

            httpResponse.Headers.CacheControl = "no-store";
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            var reserved = new Product { Name = string.Empty, IsPendingCreation = true };
            database.Products.Add(reserved);
            await database.SaveChangesAsync(cancellationToken);
            var submission = await workflow.StageAsync(reserved, name, request.Price, actor, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return workflow.Submitted(submission);
        }

        var product = new Product { Name = name, Price = request.Price };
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
