using FsCheck;
using FsCheck.Fluent;
using Xunit;
using static ProductOutboxRows;

[Trait("TestKind", "Property")]
public sealed class ProductUpdatePropertyTests(ITestOutputHelper output) : ProductUpdateTest
{
    [Fact]
    [Trait("Obligation", "UPD-PROPERTIES")]
    [Trait("Obligation", "P4-PROPERTIES")]
    public async Task Given_generated_tag_lists_When_put_runs_Then_the_semantic_oracle_holds()
    {
        const int evaluations = 20_000;
        const ulong seed = 48551;
        const ulong gamma = 17221;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var target = await SeedProductAsync(connection, cancellationToken);
        var tag = (await ReadAsync(client, target.Id, cancellationToken)).Tag;
        var startingVersion = await VersionAsync(connection, target.Id, cancellationToken);
        var counts = new int[Enum.GetValues<TagShape>().Length];
        var commits = 0;
        var generator =
            from shape in Gen.Elements(Enum.GetValues<TagShape>())
            from variant in Gen.Choose(0, 1000)
            from count in Gen.Choose(1, 5)
            from position in Gen.Choose(0, count - 1)
            from fold in Gen.Elements(true, false)
            select new GeneratedTags(shape, variant, count, position, fold);
        var property = Prop.ForAll(Arb.From(generator, Shrink), async (GeneratedTags generated) =>
        {
            var tags = Materialize(generated, tag);
            var expected = generated.Shape switch
            {
                TagShape.Absent => 428,
                TagShape.Wildcard or TagShape.Malformed => 400,
                TagShape.Strong => 204,
                _ => 412
            };

            using var response = await SendUpdateAsync(client, target.Id, ValidProduct, tags, cancellationToken);
            Assert.Equal(expected, (int)response.StatusCode);
            if (expected == 204)
            {
                var next = await ReadAsync(client, target.Id, cancellationToken);
                Assert.NotEqual(tag, next.Tag);
                tag = next.Tag;
                commits++;
            }
            counts[(int)generated.Shape]++;
            return true;
        });

        Check.One(Config.QuickThrowOnFailure.WithMaxTest(evaluations).WithReplay(seed, gamma), property);

        Assert.Equal(evaluations, counts.Sum());
        Assert.All(counts, count => Assert.True(count > 0));
        Assert.Equal(startingVersion + commits, await VersionAsync(connection, target.Id, cancellationToken));
        var persisted = await ReadAsync(client, target.Id, cancellationToken);
        Assert.Equal(new Product(target.Id, "Reading Lamp", 19.95m), persisted.Product);
        Assert.Equal(tag, persisted.Tag);
        var persistedEvents = await ReadOutboxAsync(connection, cancellationToken);
        Assert.Equal(commits, persistedEvents.Count);
        var eventIds = new HashSet<Guid>();
        for (var index = 0; index < persistedEvents.Count; index++)
        {
            var updateEvent = persistedEvents[index];
            Assert.NotEqual(Guid.Empty, updateEvent.EventId);
            Assert.True(eventIds.Add(updateEvent.EventId));
            Assert.Equal((target.Id, startingVersion + index + 1, "Reading Lamp", 19.95m),
                (updateEvent.ProductId, updateEvent.ProductVersion, updateEvent.Name, updateEvent.Price));
            Assert.Equal(0L, updateEvent.AttemptCount);
            Assert.Null(updateEvent.PublishedAt);
        }

        output.WriteLine($"UPD-ETAG-ELIGIBILITY FsCheck 3.6.0 seed {seed}/{gamma}: {counts.Sum()} evaluations, 0 discards.");
        output.WriteLine($"P4-PROPERTIES verified {eventIds.Count} distinct durable events over committed versions.");
        foreach (var shape in Enum.GetValues<TagShape>())
            output.WriteLine($"{shape}: {counts[(int)shape]}");
    }

    private enum TagShape { Absent, Strong, Weak, Nonmatching, Malformed, Wildcard }

    private sealed record GeneratedTags(TagShape Shape, int Variant, int Count, int Position, bool Fold);

    private static IEnumerable<GeneratedTags> Shrink(GeneratedTags input)
    {
        if (input.Variant > 0)
            yield return input with { Variant = input.Variant / 2 };
        if (input.Count > 1)
            yield return input with { Count = 1, Position = 0 };
        if (input.Fold)
            yield return input with { Fold = false };
    }

    private static string[] Materialize(GeneratedTags input, string currentTag)
    {
        if (input.Shape == TagShape.Absent)
            return [];

        var headers = Enumerable.Range(0, input.Count)
            .Select(index => $"\"absent-{input.Variant}-{index}\"")
            .ToArray();
        headers[input.Position] = input.Shape switch
        {
            TagShape.Strong => currentTag,
            TagShape.Weak => $"W/{currentTag}",
            TagShape.Malformed => $"\"unterminated-{input.Variant}",
            TagShape.Wildcard => "*",
            _ => currentTag.ToUpperInvariant()
        };
        return input.Fold ? [string.Join(", ", headers)] : headers;
    }
}
