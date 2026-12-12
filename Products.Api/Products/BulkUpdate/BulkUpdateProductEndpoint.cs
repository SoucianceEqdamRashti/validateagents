using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Products.Api.Products.Events;

namespace Products.Api.Products;

internal static class BulkUpdateProductEndpoint
{
    internal static void MapBulkUpdateProducts(this RouteGroupBuilder products)
    {
        products.MapPut("/bulk", BulkUpdateProducts)
            .WithName(nameof(BulkUpdateProducts))
            .WithSummary("Replace products atomically using one current strong ETag per product")
            .WithDescription("Use positive product IDs and the strong ETags returned by GET. " +
                "The first missing or stale product in request order is reported after input validation. " +
                "The body limit is 256 KiB. Successful results follow request order.")
            .WithMetadata(new RequestSizeLimitAttribute(256 * 1024))
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .Produces(StatusCodes.Status413PayloadTooLarge);
    }

    private static async Task<Results<Ok<BulkUpdateResponse>, ValidationProblem, ProblemHttpResult>> BulkUpdateProducts(
        BulkUpdateRequest request, IOptions<BulkUpdateOptions> options, IOptions<ApprovalEligibility> eligibility,
        ProductsDbContext database,
        ILogger<BulkUpdateRequest> logger, CancellationToken cancellationToken)
    {
        if (Validate(request, options.Value.MaxProducts) is { } problem)
        {
            return problem;
        }

        var items = request.Updates!;
        var ids = Array.ConvertAll(items, item => item!.Id!.Value);
        var activity = Activity.Current;
        var traceParent = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // All batches lock immutable IDs in the same order, independent of the order in the request.
        var targets = await database.Products.FromSql($"""
            SELECT * FROM "Products"
            WHERE "Id" = ANY({ids})
            ORDER BY "Id"
            FOR UPDATE
            """).ToDictionaryAsync(product => product.Id, cancellationToken);

        var results = new BulkUpdateResult[items.Length];
        var events = new ProductUpdateOutboxEntry[items.Length];
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index]!;
            var id = ids[index];
            if (!targets.TryGetValue(id, out var product) || product.IsPendingCreation)
            {
                return ItemProblem(StatusCodes.Status404NotFound, "The product does not exist.", index, id);
            }

            var name = item.Name!.Trim();
            if (eligibility.Value.RequiresApproval(product, name))
            {
                return ItemProblem(StatusCodes.Status409Conflict, "The product requires individual approval.", index, id);
            }

            if (!string.Equals(item.ExpectedVersion, ProductEntityTag.Create(id, product.Version).ToString(),
                    StringComparison.Ordinal))
            {
                return ItemProblem(StatusCodes.Status412PreconditionFailed, "The expected version is stale.", index, id);
            }

            product.Name = name;
            product.Price = item.Price!.Value;
            product.Version = checked(product.Version + 1);
            events[index] = new ProductUpdateOutboxEntry
            {
                EventId = Guid.NewGuid(),
                ProductId = id,
                ProductVersion = product.Version,
                Name = product.Name,
                Price = product.Price,
                RequestTraceParent = traceParent
            };
            results[index] = new BulkUpdateResult(id, ProductEntityTag.Create(id, product.Version).ToString());
        }

        database.ProductUpdateOutbox.AddRange(events);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var traceId = activity?.TraceId.ToHexString();
        logger.LogInformation(new EventId(4003, "BulkProductUpdateCommitted"),
            "Committed {ProductCount} product updates. Trace {TraceId}.", results.Length, traceId);
        foreach (var entry in events)
        {
            logger.LogInformation(new EventId(4001, "ProductUpdateCommitted"),
                "Updated product {ProductId} to version {ProductVersion} and queued event {EventId}. Trace {TraceId}.",
                entry.ProductId, entry.ProductVersion, entry.EventId, traceId);
        }

        return TypedResults.Ok(new BulkUpdateResponse(results));
    }

    private static ValidationProblem? Validate(BulkUpdateRequest request, int limit)
    {
        if (request.Updates is not { Length: > 0 } items || items.Length > limit)
        {
            return Error("updates", $"Supply between 1 and {limit} product updates.");
        }

        var ids = new HashSet<int>();
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            var key = $"updates[{index}]";
            if (item is null)
            {
                return Error(key, "Supply a product update.");
            }

            if (item.Id is not > 0 || !ids.Add(item.Id.Value))
            {
                return Error($"{key}.id", "Supply a positive product identifier that occurs only once.");
            }

            if (!ProductPreconditions.IsStrongTag(item.ExpectedVersion))
            {
                return Error($"{key}.expectedVersion", "Supply one strong product ETag.");
            }

            if (item.Price is null)
            {
                return Error($"{key}.price", "Supply a price.");
            }

            var replacement = new UpdateProductRequest { Name = item.Name!, Price = item.Price.Value };
            var errors = new List<ValidationResult>();
            if (!Validator.TryValidateObject(replacement, new ValidationContext(replacement), errors, validateAllProperties: true))
            {
                var error = errors[0];
                var field = error.MemberNames.First().ToLowerInvariant();
                return Error($"{key}.{field}", error.ErrorMessage!);
            }

            if (UpdateProductRequest.ContainsNul(replacement.Name))
            {
                return Error($"{key}.name", "The name cannot contain a NUL character.");
            }
        }

        return null;
    }

    private static ValidationProblem Error(string key, string reason) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [key] = [reason] });

    private static ProblemHttpResult ItemProblem(int status, string reason, int index, int id) =>
        TypedResults.Problem(statusCode: status, detail: reason,
            extensions: new Dictionary<string, object?> { ["index"] = index, ["productId"] = id });
}

public sealed record BulkUpdateRequest(BulkUpdateItem?[]? Updates);
public sealed record BulkUpdateItem(int? Id, string? ExpectedVersion, string? Name, decimal? Price);
public sealed record BulkUpdateResponse(BulkUpdateResult[] Updates);
public sealed record BulkUpdateResult(int Id, string Version);
