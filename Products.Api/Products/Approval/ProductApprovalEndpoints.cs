using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Products.Api.Authentication;
using Products.Api.Products.Events;

namespace Products.Api.Products;

internal static class ProductApprovalEndpoints
{
    internal const string StatusRoute = "GetProductApprovalStatus";

    public static void MapProductApprovals(this RouteGroupBuilder products)
    {
        var approvals = products.MapGroup("/{id:int}/approvals/{submissionId:guid}")
            .RequireAuthorization(ApiKeyAuthentication.ApprovalActorPolicy);

        approvals.MapGet("", GetStatus).WithName(StatusRoute).WithSummary("Get an approval submission and its status");
        approvals.MapPost("/revisions", Revise).WithName("ReviseProductApproval")
            .WithSummary("Submit a revision of the latest pending or rejected proposal");
        approvals.MapPost("/approve", Approve).RequireAuthorization(ApiKeyAuthentication.ApproverPolicy)
            .WithName("ApproveProductSubmission").WithSummary("Approve and activate the specified submission");
        approvals.MapPost("/reject", Reject).RequireAuthorization(ApiKeyAuthentication.ApproverPolicy)
            .WithName("RejectProductSubmission").WithSummary("Reject the specified submission and record the reason");
    }

    private static async Task<Results<Ok<ApprovalStatusResponse>, NotFound>> GetStatus(int id, Guid submissionId,
        ClaimsPrincipal caller, HttpResponse response, ProductsDbContext database, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        var actor = ApiKeyAuthentication.GetActorId(caller);
        var isApprover = ApiKeyAuthentication.CanApprove(caller);
        var submission = await database.ProductApprovalSubmissions.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == submissionId && item.ProductId == id && (isApprover || item.SubmittedBy == actor),
            cancellationToken);
        return submission is null ? TypedResults.NotFound() : TypedResults.Ok(ApprovalStatusResponse.From(submission));
    }

    private static async Task<Results<AcceptedAtRoute<ApprovalStatusResponse>, NotFound, ValidationProblem, ProblemHttpResult>>
        Revise(int id, Guid submissionId, UpdateProductRequest request, ClaimsPrincipal caller, HttpResponse response,
            ProductApprovalWorkflow workflow, ProductsDbContext database, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        if (UpdateProductRequest.ContainsNul(request.Name))
        {
            return Invalid(nameof(request.Name), "The name cannot contain a NUL character.");
        }

        var actor = ApiKeyAuthentication.GetActorId(caller)!;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var product = await workflow.LockProductAsync(id, cancellationToken);
        var previous = await database.ProductApprovalSubmissions.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == submissionId && item.ProductId == id && item.SubmittedBy == actor, cancellationToken);
        if (previous is null)
        {
            return TypedResults.NotFound();
        }

        if (product?.LatestApprovalId != submissionId || previous.Status is not (ApprovalStatus.Pending or ApprovalStatus.Rejected))
        {
            return InvalidTransition();
        }

        var submission = await workflow.StageAsync(product, request.Name.Trim(), request.Price, actor, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return workflow.Submitted(submission);
    }

    private static Task<Results<Ok<ApprovalStatusResponse>, NotFound, ForbidHttpResult, ValidationProblem, ProblemHttpResult>>
        Approve(int id, Guid submissionId, ClaimsPrincipal caller, HttpResponse response, ProductApprovalWorkflow workflow,
            ProductsDbContext database, TimeProvider clock, ILogger<ProductApprovalWorkflow> logger,
            CancellationToken cancellationToken) =>
        Decide(id, submissionId, ApiKeyAuthentication.GetActorId(caller)!, null, response, workflow, database, clock,
            logger, cancellationToken);

    private static Task<Results<Ok<ApprovalStatusResponse>, NotFound, ForbidHttpResult, ValidationProblem, ProblemHttpResult>>
        Reject(int id, Guid submissionId, RejectProductApprovalRequest request, ClaimsPrincipal caller, HttpResponse response,
            ProductApprovalWorkflow workflow, ProductsDbContext database, TimeProvider clock,
            ILogger<ProductApprovalWorkflow> logger, CancellationToken cancellationToken)
    {
        if (request.Reason.Contains('\0'))
        {
            return Task.FromResult<Results<Ok<ApprovalStatusResponse>, NotFound, ForbidHttpResult, ValidationProblem, ProblemHttpResult>>(
                Invalid(nameof(request.Reason), "The reason cannot contain a NUL character."));
        }

        return Decide(id, submissionId, ApiKeyAuthentication.GetActorId(caller)!, request.Reason.Trim(), response,
            workflow, database, clock, logger, cancellationToken);
    }

    private static async Task<Results<Ok<ApprovalStatusResponse>, NotFound, ForbidHttpResult, ValidationProblem, ProblemHttpResult>>
        Decide(int id, Guid submissionId, string actor, string? rejectionReason, HttpResponse response,
            ProductApprovalWorkflow workflow, ProductsDbContext database, TimeProvider clock,
            ILogger<ProductApprovalWorkflow> logger, CancellationToken cancellationToken)
    {
        response.Headers.CacheControl = "no-store";
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var product = await workflow.LockProductAsync(id, cancellationToken);
        var submission = await database.ProductApprovalSubmissions.SingleOrDefaultAsync(
            item => item.Id == submissionId && item.ProductId == id, cancellationToken);
        if (submission is null)
        {
            return TypedResults.NotFound();
        }

        if (product?.LatestApprovalId != submissionId || submission.Status != ApprovalStatus.Pending)
        {
            return InvalidTransition();
        }

        var approve = rejectionReason is null;
        if (approve && string.Equals(submission.SubmittedBy, actor, StringComparison.Ordinal))
        {
            return TypedResults.Forbid(authenticationSchemes: [ApiKeyAuthentication.Scheme]);
        }

        var activity = Activity.Current;
        Guid? eventId = null;
        if (approve)
        {
            product.Name = submission.Name;
            product.Price = submission.Price;
            product.Version = checked(product.Version + 1);
            product.IsPendingCreation = false;
            eventId = Guid.NewGuid();
            database.ProductUpdateOutbox.Add(new ProductUpdateOutboxEntry
            {
                EventId = eventId.Value,
                ProductId = id,
                ProductVersion = product.Version,
                Name = submission.Name,
                Price = submission.Price,
                RequestTraceParent = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null
            });
        }

        submission.Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        submission.DecidedBy = actor;
        submission.DecidedAt = clock.GetUtcNow();
        submission.RejectionReason = rejectionReason;
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(new EventId(4005, "ProductApprovalDecided"),
            "Recorded {ApprovalStatus} for product {ProductId}, submission {SubmissionId}, event {EventId}. Trace {TraceId}.",
            submission.Status, id, submissionId, eventId, activity?.TraceId.ToHexString());
        return TypedResults.Ok(ApprovalStatusResponse.From(submission));
    }

    private static ProblemHttpResult InvalidTransition() => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
        detail: "The submission no longer permits this operation.");

    private static ValidationProblem Invalid(string key, string reason) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [key] = [reason] });
}

public sealed record RejectProductApprovalRequest
{
    [Required, StringLength(1000)]
    public required string Reason { get; init; }
}
