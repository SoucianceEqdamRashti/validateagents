using Microsoft.EntityFrameworkCore;
using Products.Api.Products.Events;

namespace Products.Api.Products;

internal sealed class ProductsDbContext(DbContextOptions<ProductsDbContext> options) : DbContext(options)
{
    internal const string ProductCreationReceiptPrimaryKey = "PK_ProductCreationReceipts";

    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductCreationReceipt> ProductCreationReceipts => Set<ProductCreationReceipt>();

    public DbSet<ProductUpdateOutboxEntry> ProductUpdateOutbox => Set<ProductUpdateOutboxEntry>();

    public DbSet<ProductDeletionOutboxEntry> ProductDeletionOutbox => Set<ProductDeletionOutboxEntry>();

    public DbSet<ProductApprovalSubmission> ProductApprovalSubmissions => Set<ProductApprovalSubmission>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>().Property(product => product.Version).HasDefaultValue(1L);

        // A receipt preserves the original response independently of the product's lifecycle.
        var creationReceipts = modelBuilder.Entity<ProductCreationReceipt>();
        creationReceipts.HasKey(receipt => receipt.IdempotencyKey).HasName(ProductCreationReceiptPrimaryKey);
        creationReceipts.Property(receipt => receipt.IdempotencyKey).ValueGeneratedNever();
        creationReceipts.Property(receipt => receipt.Name).HasMaxLength(200);

        // History outlives the product, so it deliberately has no product foreign key.
        var submissions = modelBuilder.Entity<ProductApprovalSubmission>();
        submissions.Property(submission => submission.Id).ValueGeneratedNever();
        submissions.Property(submission => submission.Status).HasConversion<string>().HasMaxLength(16);
        submissions.Property(submission => submission.Name).HasMaxLength(200);
        submissions.Property(submission => submission.SubmittedBy).HasMaxLength(100);
        submissions.Property(submission => submission.DecidedBy).HasMaxLength(100);
        submissions.Property(submission => submission.RejectionReason).HasMaxLength(1000);
        submissions.HasIndex(submission => submission.ProductId).IsUnique().HasFilter("\"Status\" = 'Pending'");

        var outbox = modelBuilder.Entity<ProductUpdateOutboxEntry>();
        outbox.HasKey(entry => entry.EventId);
        outbox.Property(entry => entry.EventId).ValueGeneratedNever();
        outbox.Property(entry => entry.OccurredAt).HasDefaultValueSql("statement_timestamp()");
        outbox.Property(entry => entry.AvailableAt).HasDefaultValueSql("statement_timestamp()");
        outbox.Property(entry => entry.RequestTraceParent).HasMaxLength(55);
        outbox.HasIndex(entry => new { entry.ProductId, entry.ProductVersion }).IsUnique();
        outbox.HasIndex(entry => new { entry.AvailableAt, entry.EventId }).HasFilter("\"PublishedAt\" IS NULL");

        var deletionOutbox = modelBuilder.Entity<ProductDeletionOutboxEntry>();
        deletionOutbox.HasKey(entry => entry.EventId);
        deletionOutbox.Property(entry => entry.EventId).ValueGeneratedNever();
        deletionOutbox.Property(entry => entry.OccurredAt).HasDefaultValueSql("statement_timestamp()");
        deletionOutbox.Property(entry => entry.AvailableAt).HasDefaultValueSql("statement_timestamp()");
        deletionOutbox.Property(entry => entry.RequestTraceParent).HasMaxLength(55);
        deletionOutbox.HasIndex(entry => entry.ProductId).IsUnique();
        deletionOutbox.HasIndex(entry => new { entry.AvailableAt, entry.EventId }).HasFilter("\"PublishedAt\" IS NULL");
    }
}
