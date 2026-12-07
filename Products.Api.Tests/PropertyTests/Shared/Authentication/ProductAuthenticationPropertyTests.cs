using FsCheck;
using FsCheck.Fluent;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

[Trait("TestKind", "Property")]
public sealed class ProductAuthenticationPropertyTests(ITestOutputHelper output) : ProductAuthenticationTest
{
    [Fact]
    public async Task Given_generated_parsed_headers_When_both_routes_run_Then_access_and_isolation_hold()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var definition = Assert.Single(ReadFixture<PropertyDefinitions>("properties.json").Properties);
        Assert.Equal("AUTH-P01", definition.Id);
        Assert.Equal(0, definition.Budget.DiscardedEvaluationsAllowed);
        Assert.Equal(20_000, definition.Budget.SuccessfulEvaluations);

        var hosts = new List<(WebApplicationFactory<Program> Factory, RequestObserver Observer)>();
        try
        {
            foreach (var allowlist in Allowlists)
            {
                var observer = new RequestObserver();
                var factory = CreateFactory(DigestsFor(allowlist), observer.Configure);
                hosts.Add((factory, observer));
                _ = factory.Server;
            }

            await using var connection = await OpenDatabaseAsync(cancellationToken);
            var seeded = await SeedProductAsync(connection, cancellationToken);
            var before = await ReadProductStateAsync(connection, cancellationToken);
            var counts = new int[Enum.GetValues<HeaderFamily>().Length];
            var allowed = 0;
            var denied = 0;
            var property = Prop.ForAll(Arb.From(Generate(), Shrink), async (GeneratedHeader input) =>
            {
                var host = hosts[input.Allowlist];
                var values = Materialize(input);
                var isAllowed = values is [var key] && IsInSnapshot(input.Allowlist, key);
                var headerName = HeaderName(input.Spelling);
                var lookup = await SendAsync(host.Factory.Server, host.Observer, $"/api/products/{seeded.Id}",
                    headerName, values, cancellationToken);
                var create = await SendAsync(host.Factory.Server, host.Observer, "/api/products",
                    headerName, values, cancellationToken, isAllowed ? InvalidProduct : ValidProduct);

                if (isAllowed)
                {
                    AssertFound(lookup, seeded);
                    Assert.Equal(400, create.Status);
                    Assert.Equal(0, create.Commands);
                    allowed++;
                }
                else
                {
                    AssertDenied(lookup);
                    AssertDenied(create);
                    denied++;
                }

                counts[(int)input.Family]++;
                return true;
            });

            Check.One(Config.QuickThrowOnFailure.WithMaxTest(definition.Budget.SuccessfulEvaluations)
                .WithReplay(definition.Replay.Seed, definition.Replay.Gamma), property);

            Assert.Equal(definition.Budget.SuccessfulEvaluations, allowed + denied);
            Assert.True(allowed > 0 && denied > 0);
            Assert.All(counts, count => Assert.True(count > 0));
            AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);
            output.WriteLine(
                $"{definition.Id} FsCheck 3.6.0 seed {definition.Replay.Seed}/{definition.Replay.Gamma}: " +
                $"{allowed + denied} evaluations, {2 * (allowed + denied)} requests, 0 discards, " +
                $"{allowed} authorized, {denied} denied.");
            foreach (var family in Enum.GetValues<HeaderFamily>())
            {
                output.WriteLine($"{family}: {counts[(int)family]}");
            }
        }
        finally
        {
            foreach (var host in hosts)
            {
                await host.Factory.DisposeAsync();
            }
        }
    }

    private bool IsInSnapshot(int allowlist, string key) =>
        (allowlist is 1 or 3 && string.Equals(key, ApiKey, StringComparison.Ordinal)) ||
        (allowlist is 2 or 3 && string.Equals(key, KeyB, StringComparison.Ordinal));

    private string[] Materialize(GeneratedHeader input) => input.Family switch
    {
        HeaderFamily.Missing => [],
        HeaderFamily.Identity => [Identity(input.Variant % 3)],
        HeaderFamily.Text => [GenerateText(input)],
        HeaderFamily.PaddedOrJoined => [(input.Variant % 5) switch
        {
            0 => Token("leading-space"),
            1 => Token("trailing-space"),
            2 => Token("tab-padded"),
            3 => Token("comma-joined"),
            _ => Token("semicolon-joined")
        }],
        HeaderFamily.Repeated => Enumerable.Range(0, input.Cardinality)
            .Select(index => Identity((input.Variant + (input.Pattern % 2 == 0 ? index : 0)) % 4)).ToArray(),
        _ => throw new InvalidDataException("Unknown generated credential family.")
    };

    private string Identity(int index) => index switch
    {
        0 => ApiKey,
        1 => KeyB,
        2 => OtherKey,
        3 => string.Empty,
        _ => throw new InvalidDataException("Unknown generated credential identity.")
    };

    private static string GenerateText(GeneratedHeader input)
    {
        const string lowerHex = "0123456789abcdef";
        var text = new char[input.Width];
        for (var index = 0; index < text.Length; index++)
        {
            text[index] = lowerHex[(input.Pattern * (index + 1) + index) % lowerHex.Length];
        }

        if (text.Length > 0)
        {
            var position = input.Position % text.Length;
            text[position] = (input.Variant % 6) switch
            {
                0 => text[position],
                1 => 'A',
                2 => 'g',
                3 => 'ä',
                4 => ' ',
                _ => '\t'
            };
        }

        return new string(text);
    }

    private static string HeaderName(int spelling)
    {
        const string canonical = "X-API-Key";
        return spelling switch
        {
            0 => canonical,
            1 => canonical.ToLowerInvariant(),
            _ => string.Create(canonical.Length, spelling, (name, mask) =>
            {
                for (var index = 0; index < name.Length; index++)
                {
                    name[index] = ((mask >> index) & 1) == 0
                        ? char.ToLowerInvariant(canonical[index])
                        : char.ToUpperInvariant(canonical[index]);
                }
            })
        };
    }

    private static Gen<GeneratedHeader> Generate() =>
        from allowlist in Gen.Choose(0, 3)
        from spelling in Gen.Frequency((2, Gen.Elements(0, 1)), (1, Gen.Choose(2, 511)))
        from family in Gen.Frequency(
            (1, Gen.Constant(HeaderFamily.Missing)), (5, Gen.Constant(HeaderFamily.Identity)),
            (5, Gen.Constant(HeaderFamily.Text)), (2, Gen.Constant(HeaderFamily.PaddedOrJoined)),
            (3, Gen.Constant(HeaderFamily.Repeated)))
        from variant in Gen.Choose(0, 29)
        from width in Gen.Frequency((2, Gen.Elements(0, 1, 63, 64, 65)), (1, Gen.Choose(0, 96)))
        from position in Gen.Choose(0, 95)
        from pattern in Gen.Choose(0, 15)
        from cardinality in Gen.Choose(2, 8)
        select new GeneratedHeader(allowlist, spelling, family, variant, width, position, pattern, cardinality);

    private static IEnumerable<GeneratedHeader> Shrink(GeneratedHeader input)
    {
        if (input.Family != HeaderFamily.Missing)
            yield return input with { Family = HeaderFamily.Missing };
        if (input.Family == HeaderFamily.Repeated)
        {
            yield return input with { Family = HeaderFamily.Identity };
            if (input.Cardinality > 2)
                yield return input with { Cardinality = 2 };
        }
        if (input.Spelling > 0)
            yield return input with { Spelling = 0 };
        if (input.Width > 0)
            yield return input with { Width = input.Width / 2 };
        if (input.Position > 0)
            yield return input with { Position = 0 };
        if (input.Variant > 0)
            yield return input with { Variant = 0 };
    }

    private enum HeaderFamily { Missing, Identity, Text, PaddedOrJoined, Repeated }

    private sealed record GeneratedHeader(int Allowlist, int Spelling, HeaderFamily Family, int Variant,
        int Width, int Position, int Pattern, int Cardinality);

    private sealed record PropertyDefinitions(PropertyDefinition[] Properties);
    private sealed record PropertyDefinition(string Id, PropertyBudget Budget, PropertyReplay Replay);
    private sealed record PropertyBudget(int SuccessfulEvaluations, int DiscardedEvaluationsAllowed);
    private sealed record PropertyReplay(ulong Seed, ulong Gamma);
}
