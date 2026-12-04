using Microsoft.Net.Http.Headers;

namespace Products.Api.Products;

internal static class ProductEntityTag
{
    internal static EntityTagHeaderValue Create(int id, long version) =>
        new(FormattableString.Invariant($"\"product-{id}-{version}\""));
}
