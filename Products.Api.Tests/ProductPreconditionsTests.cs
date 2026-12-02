using System.Reflection;
using Microsoft.Extensions.Primitives;
using Xunit;

public sealed class ProductPreconditionsTests
{
    private delegate bool TryMatchTags(StringValues values, ReadOnlySpan<char> currentTag, out bool matches);

    [Fact]
    public void Given_matching_strong_tag_When_parsed_Then_parse_succeeds_and_reports_a_match()
    {
        const string currentTag = "\"product-7-3\"";
        var values = new StringValues(currentTag);

        // The parser is internal. Bind it from the production assembly without starting the host.
        var parserType = typeof(Program).Assembly.GetType("Products.Api.Products.ProductPreconditions");
        Assert.NotNull(parserType);
        var method = parserType.GetMethod(nameof(TryMatchTags), BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var tryMatchTags = method.CreateDelegate<TryMatchTags>();

        var parsed = tryMatchTags(values, currentTag.AsSpan(), out var matches);

        Assert.True(parsed);
        Assert.True(matches);
    }
}
