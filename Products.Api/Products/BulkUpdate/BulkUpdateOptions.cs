using System.ComponentModel.DataAnnotations;

namespace Products.Api.Products;

internal sealed class BulkUpdateOptions
{
    internal const string SectionName = "Products:BulkUpdate";

    [Range(1, 100)]
    public int MaxProducts { get; init; } = 50;
}
