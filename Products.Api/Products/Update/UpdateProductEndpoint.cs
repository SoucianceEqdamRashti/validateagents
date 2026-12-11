using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
using Products.Api.Authentication;
using Products.Api.Products.Events;

namespace Products.Api.Products;

internal static class UpdateProductEndpoint
{
    internal static void MapUpdateProduct(this RouteGroupBuilder products)
    {
        products.MapPut("/{id:int}", UpdateProduct)
            .WithName(nameof(UpdateProduct))
            .WithSummary("Update a product using its current ETag")
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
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

    private static async Task<Results<NoContent, NotFound, ValidationProblem, ProblemHttpResult,
        ForbidHttpResult, AcceptedAtRoute<ApprovalStatusResponse>>> UpdateProduct(
        int id, UpdateProductRequest request, HttpContext http, ClaimsPrincipal caller, ProductsDbContext database,
        IOptions<ApprovalEligibility> eligibility, ProductApprovalWorkflow workflow,
        ILogger<UpdateProductRequest> logger, CancellationToken cancellationToken)
    {
        if (UpdateProductRequest.ContainsNul(request.Name))
        {
            return ValidationError(nameof(request.Name), "The name cannot contain a NUL character.");
        }

        var target = database.Products.Where(product => product.Id == id && !product.IsPendingCreation);
        var current = await target.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return TypedResults.NotFound();
        }

        if (!http.Request.Headers.TryGetValue(HeaderNames.IfMatch, out var ifMatch))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status428PreconditionRequired,
                detail: "Supply the product ETag in the If-Match header.");
        }

        var currentTag = ProductEntityTag.Create(id, current.Version);
        if (!ProductPreconditions.TryMatchTags(ifMatch, currentTag.Tag.AsSpan(), out var matches))
        {
            return ValidationError(HeaderNames.IfMatch, "Supply valid entity tags without a wildcard.");
        }

        if (!matches)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status412PreconditionFailed);
        }

        var name = request.Name.Trim();
        if (eligibility.Value.RequiresApproval(current, name))
        {
            var actor = ApiKeyAuthentication.GetActorId(caller);
            if (actor is null)
            {
                return TypedResults.Forbid(authenticationSchemes: [ApiKeyAuthentication.Scheme]);
            }

            http.Response.Headers.CacheControl = "no-store";
            await using var staging = await database.Database.BeginTransactionAsync(cancellationToken);
            var locked = await workflow.LockProductAsync(id, cancellationToken);
            if (locked is null || locked.Version != current.Version)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status412PreconditionFailed);
            }

            var submission = await workflow.StageAsync(locked, name, request.Price, actor, cancellationToken);
            await staging.CommitAsync(cancellationToken);
            return workflow.Submitted(submission);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // Staging keeps the active ETag, so the latest submission separately fences this immediate write.
        var updated = await target.Where(product => product.Version == current.Version && product.LatestApprovalId == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(product => product.Name, name)
                .SetProperty(product => product.Price, request.Price)
                .SetProperty(product => product.Version, product => product.Version + 1), cancellationToken);

        if (updated != 1)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status412PreconditionFailed);
        }

        var entry = new ProductUpdateOutboxEntry
        {
            EventId = Guid.NewGuid(),
            ProductId = id,
            ProductVersion = current.Version + 1,
            Name = name,
            Price = request.Price
        };
        database.ProductUpdateOutbox.Add(entry);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation(new EventId(4001, "ProductUpdateCommitted"),
            "Updated product {ProductId} to version {ProductVersion} and queued event {EventId}. Trace {TraceId}.",
            id, entry.ProductVersion, entry.EventId, Activity.Current?.TraceId.ToHexString());
        return TypedResults.NoContent();
    }

    private static ValidationProblem ValidationError(string key, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [key] = [message] });
}

/// <summary>The replacement name and price of an existing product.</summary>
public sealed record UpdateProductRequest
{
    internal static bool ContainsNul(string name) => name.Contains('\0');

    [Required, StringLength(200)]
    public required string Name { get; init; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335", ParseLimitsInInvariantCulture = true)]
    public required decimal Price { get; init; }
}
