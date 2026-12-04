using Microsoft.EntityFrameworkCore;
using Products.Api.Products.Events;

namespace Products.Api.Products;

internal sealed class ProductsDbContext(DbContextOptions<ProductsDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductUpdateOutboxEntry> ProductUpdateOutbox => Set<ProductUpdateOutboxEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>().Property(product => product.Version).HasDefaultValue(1L);

        var outbox = modelBuilder.Entity<ProductUpdateOutboxEntry>();
        outbox.HasKey(entry => entry.EventId);
        outbox.Property(entry => entry.EventId).ValueGeneratedNever();
        outbox.Property(entry => entry.OccurredAt).HasDefaultValueSql("statement_timestamp()");
        outbox.Property(entry => entry.AvailableAt).HasDefaultValueSql("statement_timestamp()");
        outbox.HasIndex(entry => new { entry.ProductId, entry.ProductVersion }).IsUnique();
        outbox.HasIndex(entry => new { entry.AvailableAt, entry.EventId }).HasFilter("\"PublishedAt\" IS NULL");
    }
}
