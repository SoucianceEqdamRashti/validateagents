using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Products.Api.Products;

internal static class ProductPreconditions
{
    internal static EntityTagHeaderValue CreateTag(int id, long version) =>
        new(FormattableString.Invariant($"\"product-{id}-{version}\""));

    internal static bool TryMatchTags(StringValues values, ReadOnlySpan<char> currentTag, out bool matches)
    {}

    private static bool IsOpaqueTagContent(ReadOnlySpan<char> content)
    {
        foreach (var character in content)
        {
            // RFC 9110 etagc permits visible ASCII except quotes, and obs-text.
            if (character is not ('!' or (>= '#' and <= '~') or (>= '\x80' and <= '\xFF')))
            {
                return false;
            }
        }

        return true;
    }
}
