using System.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Products.Api.Products;

internal sealed class ProductApprovalWorkflow(ProductsDbContext database, TimeProvider clock,
    ILogger<ProductApprovalWorkflow> logger)
{
    // Product mutations acquire this row before reading or writing its submissions.
    public Task<Product?> LockProductAsync(int id, CancellationToken cancellationToken) =>
        database.Products.FromSql($"""SELECT * FROM "Products" WHERE "Id" = {id} FOR UPDATE""")
            .SingleOrDefaultAsync(cancellationToken);

    // The caller commits both the new revision and the change to the product's latest revision.
    public async Task<ProductApprovalSubmission> StageAsync(Product product, string name, decimal price,
        string actor, CancellationToken cancellationToken)
    {
        await ClosePendingAsync(database, product.Id, ApprovalStatus.Superseded, cancellationToken);
        var submission = new ProductApprovalSubmission
        {
            Id = Guid.NewGuid(),
            ProductId = product.Id,
            Name = name,
            Price = price,
            SubmittedBy = actor,
            SubmittedAt = clock.GetUtcNow(),
            Status = ApprovalStatus.Pending
        };
        product.LatestApprovalId = submission.Id;
        database.ProductApprovalSubmissions.Add(submission);
        await database.SaveChangesAsync(cancellationToken);
        return submission;
    }

    public static Task<int> ClosePendingAsync(ProductsDbContext database, int productId, ApprovalStatus status,
        CancellationToken cancellationToken) =>
        database.ProductApprovalSubmissions
            .Where(submission => submission.ProductId == productId && submission.Status == ApprovalStatus.Pending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(submission => submission.Status, status), cancellationToken);

    public AcceptedAtRoute<ApprovalStatusResponse> Submitted(ProductApprovalSubmission submission)
    {
        logger.LogInformation(new EventId(4004, "ProductApprovalSubmitted"),
            "Submitted product {ProductId} for approval as {SubmissionId}. Trace {TraceId}.",
            submission.ProductId, submission.Id, Activity.Current?.TraceId.ToHexString());
        return TypedResults.AcceptedAtRoute(ApprovalStatusResponse.From(submission), ProductApprovalEndpoints.StatusRoute,
            new { id = submission.ProductId, submissionId = submission.Id });
    }
}
