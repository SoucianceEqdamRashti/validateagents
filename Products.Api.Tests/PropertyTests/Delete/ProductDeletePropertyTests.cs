using System.Net;
using System.Security.Cryptography;
using FsCheck;
using FsCheck.Fluent;
using Npgsql;
using Xunit;
using static ProductOutboxRows;

[Trait("TestKind", "Property")]
public sealed class ProductDeletePropertyTests(ITestOutputHelper output) : ProductUpdateTest
{
    [Fact]
    [Trait("Obligation", "PROD-05-ISOLATION")]
    [Trait("Obligation", "PROD-05-PRECONDITION")]
    [Trait("Obligation", "PROD-05-ROLLBACK")]
    public async Task Given_generated_rejections_When_deleting_Then_no_product_or_event_changes()
    {
        const int evaluations = 20_000;
        const ulong seed = 42005;
        const ulong gamma = 25029;
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var application = CreateFactory();
        using var anonymous = application.CreateClient();
        using var authorized = CreateAuthenticatedClient(application);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var initial = await ReadAsync(authorized, product.Id, cancellationToken);
        var otherCredential = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var counts = new int[Enum.GetValues<Rejection>().Length];

        var generator =
            from rejection in Gen.Elements(Enum.GetValues<Rejection>())
            from variant in Gen.Choose(0, 1000)
            from tail in Gen.Choose(0, 4)
            select new GeneratedRequest(rejection, variant, tail);
        var property = Prop.ForAll(Arb.From(generator, Shrink), async (GeneratedRequest generated) =>
        {
            var weak = $"W/{initial.Tag}";
            var foreignTags = Enumerable.Range(0, generated.Tail + 1)
                .Select(index => $"\"foreign-{generated.Variant}-{index}\"").ToArray();
            (string[] Credentials, string[] Tags, HttpStatusCode Status) scenario = generated.Rejection switch
            {
                Rejection.MissingCredential => (Array.Empty<string>(), [initial.Tag], HttpStatusCode.Unauthorized),
                Rejection.UnknownCredential => ([otherCredential], [initial.Tag], HttpStatusCode.Unauthorized),
                Rejection.DuplicateCredential => ([ApiKey, ApiKey], [initial.Tag], HttpStatusCode.Unauthorized),
                Rejection.MalformedCredential => (["g" + ApiKey[1..]], [initial.Tag], HttpStatusCode.Unauthorized),
                Rejection.MissingTag => ([ApiKey], [], HttpStatusCode.PreconditionRequired),
                Rejection.Wildcard => ([ApiKey], [.. foreignTags, "*"], HttpStatusCode.BadRequest),
                Rejection.MalformedTag => ([ApiKey], [initial.Tag, $"\"unterminated-{generated.Variant}"], HttpStatusCode.BadRequest),
                Rejection.WeakTag => ([ApiKey], [.. foreignTags, weak], HttpStatusCode.PreconditionFailed),
                Rejection.ForeignTag => ([ApiKey], foreignTags, HttpStatusCode.PreconditionFailed),
                _ => throw new InvalidOperationException("Unhandled rejection scenario.")
            };
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/products/{product.Id}");
            if (scenario.Credentials.Length > 0)
                Assert.True(request.Headers.TryAddWithoutValidation("X-API-Key", scenario.Credentials));
            if (scenario.Tags.Length > 0)
                Assert.True(request.Headers.TryAddWithoutValidation("If-Match", scenario.Tags));

            using var response = await anonymous.SendAsync(request, cancellationToken);
            Assert.Equal(scenario.Status, response.StatusCode);
            counts[(int)generated.Rejection]++;
            return true;
        });

        Check.One(Config.QuickThrowOnFailure.WithMaxTest(evaluations).WithReplay(seed, gamma), property);

        Assert.Equal(evaluations, counts.Sum());
        Assert.All(counts, count => Assert.True(count > 0));
        Assert.Equal(initial, await ReadAsync(authorized, product.Id, cancellationToken));
        await using var deletionCount = new NpgsqlCommand("""SELECT count(*) FROM "ProductDeletionOutbox" """, connection);
        Assert.Equal(0L, await deletionCount.ExecuteScalarAsync(cancellationToken));
        Assert.Empty(await ReadOutboxAsync(connection, cancellationToken));
        output.WriteLine($"FsCheck 3.6.0 seed {seed}/{gamma}. {evaluations} generated requests, no discards.");
        foreach (var rejection in Enum.GetValues<Rejection>())
            output.WriteLine($"{rejection} {counts[(int)rejection]}");
    }

    private static IEnumerable<GeneratedRequest> Shrink(GeneratedRequest generated)
    {
        if (generated.Variant > 0)
            yield return generated with { Variant = generated.Variant / 2 };
        if (generated.Tail > 0)
            yield return generated with { Tail = generated.Tail / 2 };
    }

    private enum Rejection
    {
        MissingCredential, UnknownCredential, DuplicateCredential, MalformedCredential,
        MissingTag, Wildcard, MalformedTag, WeakTag, ForeignTag
    }

    private sealed record GeneratedRequest(Rejection Rejection, int Variant, int Tail);
}
