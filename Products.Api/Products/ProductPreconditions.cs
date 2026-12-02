using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Products.Api.Products;

internal static class ProductPreconditions
{
    internal static EntityTagHeaderValue CreateTag(int id, long version) =>
        new(FormattableString.Invariant($"\"product-{id}-{version}\""));

    internal static bool TryMatchTags(StringValues values, ReadOnlySpan<char> currentTag, out bool matches)
    {
        const string optionalWhitespace = " \t";
        matches = false;
        var hasTag = false;

        foreach (var value in values)
        {
            var remaining = value.AsSpan().TrimStart(optionalWhitespace);
            while (!remaining.IsEmpty)
            {
                if (remaining[0] == ',')
                {
                    remaining = remaining[1..].TrimStart(optionalWhitespace);
                    continue;
                }

                var weak = remaining.StartsWith("W/", StringComparison.Ordinal);
                var tag = weak ? remaining[2..] : remaining;
                if (tag.IsEmpty || tag[0] != '"')
                {
                    return false;
                }

                var contentLength = tag[1..].IndexOf('"');
                if (contentLength < 0 || !IsOpaqueTagContent(tag.Slice(1, contentLength)))
                {
                    return false;
                }

                var tagLength = contentLength + 2;
                hasTag = true;
                matches |= !weak && tag[..tagLength].SequenceEqual(currentTag);
                remaining = tag[tagLength..].TrimStart(optionalWhitespace);
                if (!remaining.IsEmpty && remaining[0] != ',')
                {
                    return false;
                }
            }
        }

        return hasTag;
    }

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
