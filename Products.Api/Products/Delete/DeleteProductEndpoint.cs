using System.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;
using Products.Api.Products.Events;

namespace Products.Api.Products;

internal static class DeleteProductEndpoint
{
    internal static void MapDeleteProduct(this RouteGroupBuilder products)
    {
        products.MapDelete("/{id:int}", DeleteProduct)
            .WithName(nameof(DeleteProduct))
            .WithSummary("Delete a product using its current ETag")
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

    private static async Task<Results<NoContent, NotFound, ValidationProblem, ProblemHttpResult>> DeleteProduct(
        int id, HttpRequest request, ProductsDbContext database, ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var target = database.Products.Where(product => product.Id == id && !product.IsPendingCreation);
        var version = await target.Select(product => (long?)product.Version).SingleOrDefaultAsync(cancellationToken);
        if (version is null)
        {
            return TypedResults.NotFound();
        }

        if (!request.Headers.TryGetValue(HeaderNames.IfMatch, out var tags))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status428PreconditionRequired,
                detail: "Supply the product ETag in the If-Match header.");
        }

        if (!ProductPreconditions.TryMatchTags(tags, ProductEntityTag.Create(id, version.Value).Tag.AsSpan(), out var matches))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [HeaderNames.IfMatch] = ["Supply valid entity tags without a wildcard."]
            });
        }

        if (!matches)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status412PreconditionFailed);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var deleted = await target.Where(product => product.Version == version.Value).ExecuteDeleteAsync(cancellationToken);
        if (deleted != 1)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status412PreconditionFailed);
        }

        await ProductApprovalWorkflow.ClosePendingAsync(database, id, ApprovalStatus.Deleted, cancellationToken);

        var activity = Activity.Current;
        var entry = new ProductDeletionOutboxEntry
        {
            EventId = Guid.NewGuid(),
            ProductId = id,
            ProductVersion = version.Value,
            RequestTraceParent = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null
        };
        database.ProductDeletionOutbox.Add(entry);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        loggerFactory.CreateLogger(typeof(DeleteProductEndpoint)).LogInformation(new EventId(4002, "ProductDeletionCommitted"),
            "Deleted product {ProductId} at version {ProductVersion} and queued event {EventId}. Trace {TraceId}.",
            id, entry.ProductVersion, entry.EventId, activity?.TraceId.ToHexString());
        return TypedResults.NoContent();
    }
}
