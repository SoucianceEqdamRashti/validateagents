namespace Products.Api.Products;

internal sealed class ProductApprovalSubmission
{
    public Guid Id { get; init; }
    public int ProductId { get; init; }
    public required string Name { get; init; }
    public decimal Price { get; init; }
    public required string SubmittedBy { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public ApprovalStatus Status { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? RejectionReason { get; set; }
}

internal enum ApprovalStatus
{
    Pending,
    Approved,
    Rejected,
    Superseded,
    Deleted
}

public sealed record ApprovalStatusResponse(Guid SubmissionId, int ProductId, string Status, string Name,
    decimal Price, string SubmittedBy, DateTimeOffset SubmittedAt, string? DecidedBy, DateTimeOffset? DecidedAt,
    string? RejectionReason)
{
    internal static ApprovalStatusResponse From(ProductApprovalSubmission submission) =>
        new(submission.Id, submission.ProductId, submission.Status.ToString().ToLowerInvariant(), submission.Name,
            submission.Price, submission.SubmittedBy, submission.SubmittedAt, submission.DecidedBy,
            submission.DecidedAt, submission.RejectionReason);
}
