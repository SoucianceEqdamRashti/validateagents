using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductDeleteTests(ITestOutputHelper output) : ProductUpdateTest
{
    private readonly ITestOutputHelper scheduleOutput = output;

    [Fact]
    [Trait("Obligation", "PROD-05-COMMIT")]
    [Trait("Obligation", "PROD-05-NOTFOUND")]
    public async Task Given_a_current_tag_When_deleting_Then_the_product_is_no_longer_retrievable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var other = await SeedProductAsync(connection, cancellationToken);
        var otherBefore = await ReadAsync(client, other.Id, cancellationToken);
        var (_, tag) = await ReadAsync(client, product.Id, cancellationToken);
        var version = await VersionAsync(connection, product.Id, cancellationToken);
        var before = await DatabaseTimeAsync(connection, cancellationToken);

        using var delete = await SendDeleteAsync(client, product.Id, [tag], cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        using var lookup = await client.GetAsync($"/api/products/{product.Id}", cancellationToken);
        using var repeat = await SendDeleteAsync(client, product.Id, [tag], cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, repeat.StatusCode);
        Assert.Equal(otherBefore, await ReadAsync(client, other.Id, cancellationToken));

        var deletionEvent = Assert.Single(await ReadDeletionEventsAsync(connection, cancellationToken));
        Assert.NotEqual(Guid.Empty, deletionEvent.EventId);
        Assert.Equal((product.Id, version), (deletionEvent.ProductId, deletionEvent.Version));
        Assert.Equal(DateTimeKind.Utc, deletionEvent.OccurredAt.Kind);
        Assert.InRange(deletionEvent.OccurredAt, before, await DatabaseTimeAsync(connection, cancellationToken));
        Assert.Empty(await ReadOutboxAsync(connection, cancellationToken));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    [Trait("Obligation", "PROD-05-ISOLATION")]
    [Trait("Obligation", "PROD-05-PRECONDITION")]
    [Trait("Obligation", "PROD-05-ROLLBACK")]
    public async Task Given_denied_or_unmatched_requests_When_deleting_Then_state_is_unchanged(string environment)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], observer.Configure, environment);
        using var client = CreateAuthenticatedClient(factory);
        using var anonymous = factory.CreateClient();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var unrelated = await SeedProductAsync(connection, cancellationToken);
        var original = await ReadAsync(client, product.Id, cancellationToken);
        var foreignTag = (await ReadAsync(client, unrelated.Id, cancellationToken)).Tag;

        using var updated = await SendUpdateAsync(client, product.Id, ValidProduct, [original.Tag], cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        var current = await ReadAsync(client, product.Id, cancellationToken);
        var updateEvents = await ReadOutboxAsync(connection, cancellationToken);
        var otherCredential = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

        (string[]? Credentials, bool Authorized)[] credentials =
        [
            ([ApiKey], true), (null, false), ([otherCredential], false),
            ([ApiKey, ApiKey], false), (["invalid-format"], false)
        ];
        (string[] Tags, HttpStatusCode ForExistingProduct)[] preconditions =
        [
            ([], HttpStatusCode.PreconditionRequired),
            (["*"], HttpStatusCode.BadRequest),
            ([$"{current.Tag},bad"], HttpStatusCode.BadRequest),
            ([$"W/{current.Tag}"], HttpStatusCode.PreconditionFailed),
            ([foreignTag], HttpStatusCode.PreconditionFailed),
            ([original.Tag], HttpStatusCode.PreconditionFailed),
            ([current.Tag], HttpStatusCode.NoContent),
            ([foreignTag, $"W/{current.Tag}, {current.Tag}"], HttpStatusCode.NoContent)
        ];

        foreach (var (keys, authorized) in credentials)
        foreach (var id in new[] { product.Id, 0 })
        foreach (var (tags, forExistingProduct) in preconditions)
        {
            var expected = !authorized ? HttpStatusCode.Unauthorized : id == 0 ? HttpStatusCode.NotFound : forExistingProduct;
            // Exercise the two committing combinations below without removing the matrix fixture.
            if (expected == HttpStatusCode.NoContent)
                continue;

            observer.StartRequest();
            using var response = await SendDeleteAsync(anonymous, id, tags, cancellationToken, keys);
            Assert.Equal(expected, response.StatusCode);
            if (!authorized)
            {
                Assert.Equal("ApiKey", Assert.Single(response.Headers.WwwAuthenticate).ToString());
                Assert.Null(response.Content.Headers.ContentType);
                Assert.Empty(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                Assert.Equal(0, observer.Commands);
            }
            if (expected is HttpStatusCode.PreconditionRequired or HttpStatusCode.BadRequest)
            {
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                Assert.Equal((int)expected, problem.GetProperty("status").GetInt32());
                if (expected == HttpStatusCode.PreconditionRequired)
                {
                    var detail = problem.GetProperty("detail").GetString();
                    Assert.Contains("ETag", detail);
                    Assert.Contains("If-Match", detail);
                }
                else
                {
                    var error = Assert.Single(problem.GetProperty("errors").GetProperty("If-Match").EnumerateArray());
                    Assert.Contains("wildcard", error.GetString());
                }
            }
            Assert.Equal(current, await ReadAsync(client, product.Id, cancellationToken));
            Assert.Empty(await ReadDeletionEventsAsync(connection, cancellationToken));
            Assert.Equal<OutboxRow>(updateEvents, await ReadOutboxAsync(connection, cancellationToken));
        }

        using var committed = await SendDeleteAsync(client, product.Id, [foreignTag, $"W/{current.Tag}, {current.Tag}"],
            cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, committed.StatusCode);
        var deletion = Assert.Single(await ReadDeletionEventsAsync(connection, cancellationToken));
        var update = Assert.Single(await ReadOutboxAsync(connection, cancellationToken));
        Assert.Equal((update.ProductId, update.ProductVersion), (deletion.ProductId, deletion.Version));
        Assert.NotEqual(update.EventId, deletion.EventId);

        using var singleTagDelete = await SendDeleteAsync(client, unrelated.Id, [foreignTag], cancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, singleTagDelete.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Obligation", "PROD-05-ROLLBACK")]
    public async Task Given_a_database_failure_When_deleting_Then_neither_change_commits(bool failEventInsert)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], logs.Configure);
        using var client = CreateAuthenticatedClient(factory);
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(connection, cancellationToken);
        var current = await ReadAsync(client, product.Id, cancellationToken);
        await ExecuteAsync(connection,
            """
            CREATE FUNCTION reject_test_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'test write failed';
            END;
            $$;
            """, cancellationToken);
        await ExecuteAsync(connection, failEventInsert
            ? """CREATE TRIGGER reject_test_write BEFORE INSERT ON "ProductDeletionOutbox" FOR EACH ROW EXECUTE FUNCTION reject_test_write();"""
            : """CREATE TRIGGER reject_test_write BEFORE DELETE ON "Products" FOR EACH ROW EXECUTE FUNCTION reject_test_write();""",
            cancellationToken);

        using var response = await SendDeleteAsync(client, product.Id, [current.Tag], cancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(current, await ReadAsync(client, product.Id, cancellationToken));
        Assert.Empty(await ReadDeletionEventsAsync(connection, cancellationToken));
        Assert.Empty(await ReadOutboxAsync(connection, cancellationToken));
        Assert.DoesNotContain(logs.Snapshot, entry => entry.Name == "ProductDeletionCommitted");
    }

    private static async Task<HttpResponseMessage> SendDeleteAsync(HttpClient client, int id, string[] tags,
        CancellationToken cancellationToken, string[]? credentials = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/products/{id}");
        if (tags.Length > 0)
            Assert.True(request.Headers.TryAddWithoutValidation("If-Match", tags));
        if (credentials is { Length: > 0 })
            Assert.True(request.Headers.TryAddWithoutValidation("X-API-Key", credentials));

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<DateTime> DatabaseTimeAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT statement_timestamp()", connection);
        return Assert.IsType<DateTime>(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<IReadOnlyList<DeletionEvent>> ReadDeletionEventsAsync(NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """SELECT "EventId", "ProductId", "ProductVersion", "OccurredAt" FROM "ProductDeletionOutbox" """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<DeletionEvent>();
        while (await reader.ReadAsync(cancellationToken))
            rows.Add(new DeletionEvent(reader.GetGuid(0), reader.GetInt32(1), reader.GetInt64(2), reader.GetDateTime(3)));
        return rows;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record DeletionEvent(Guid EventId, int ProductId, long Version, DateTime OccurredAt);
}
