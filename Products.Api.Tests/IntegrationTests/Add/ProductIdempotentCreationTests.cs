using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Xunit;
using static Products.Api.Tests.IntegrationTests.Approval.ApprovalTestConfiguration;

public sealed partial class ProductIdempotentCreationTests : ProductAuthenticationTest
{
    private const string HeaderName = "Idempotency-Key";

    [Fact]
    [Trait("Obligation", "PROD-09-COMMIT")]
    [Trait("Obligation", "PROD-09-REPLAY")]
    [Trait("Obligation", "PROD-09-DIAGNOSTICS")]
    public async Task Given_a_committed_key_When_normalized_input_is_replayed_Then_returns_the_original_creation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], logs.Configure);
        using var client = CreateAuthenticatedClient(factory);
        var key = Guid.NewGuid().ToString();

        using var initial = await SendCreateAsync(client, "  Reading Lamp  ", 19.90m, ct, key);
        using var replayRequest = new HttpRequestMessage(HttpMethod.Post, "/api/products")
        {
            Content = new StringContent("""{"price":19.9,"name":"Reading Lamp"}""",
                System.Text.Encoding.UTF8, "application/json")
        };
        replayRequest.Headers.Add(HeaderName, key);
        using var replay = await client.SendAsync(replayRequest, ct);

        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        var created = await ReadProductAsync(initial, ct);
        Assert.Equal("Reading Lamp", created.Name);
        Assert.Equal(19.9m, created.Price);
        Assert.Equal(created, await ReadProductAsync(replay, ct));
        Assert.NotNull(initial.Headers.Location);
        Assert.Equal(initial.Headers.Location, replay.Headers.Location);
        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((1L, 1L, 0L), await ReadCountsAsync(database, ct));
        Assert.Empty(await ProductOutboxRows.ReadOutboxAsync(database, ct));
        var creation = Assert.Single(logs.Snapshot, log => log.Name == "ProductCreated");
        Assert.Equal(created.Id, Assert.IsType<int>(creation.Fields["ProductId"]));
        Assert.Matches("^[0-9a-f]{32}$", Assert.IsType<string>(creation.Fields["TraceId"]));
        Assert.NotEqual(new string('0', 32), creation.Fields["TraceId"]);
        foreach (var privateValue in new[] { ApiKey, key, created.Name })
        {
            Assert.DoesNotContain(privateValue, creation.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(creation.Fields, field => field.Value?.ToString() == privateValue);
        }
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("fdfb963a-c1ba-4240-7252-cff9ef23a800")]
    [InlineData("FDFB963A-C1BA-4240-B252-CFF9EF23A800")]
    [InlineData("fdfb963ac1ba4240b252cff9ef23a800")]
    [InlineData("fdfb963a-c1ba-1240-b252-cff9ef23a800")]
    [InlineData("fdfb963a-c1ba-4240-b252-cff9ef23a800,fdfb963a-c1ba-4240-b252-cff9ef23a800")]
    [InlineData("fdfb963a-c1ba-4240-b252-cff9ef23a800", "fdfb963a-c1ba-4240-b252-cff9ef23a800")]
    [Trait("Obligation", "PROD-09-VALIDATE")]
    public async Task Given_an_invalid_key_When_creating_with_valid_input_Then_rejects_without_durable_effects(
        string firstKey, string? secondKey = null)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        using var response = await SendCreateAsync(client, "Reading Lamp", 19.9m, ct,
            secondKey is null ? [firstKey] : [firstKey, secondKey]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((0L, 0L, 0L), await ReadCountsAsync(database, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-VALIDATE")]
    public async Task Given_an_explicitly_empty_key_When_creating_with_valid_input_Then_rejects_without_durable_effects()
    {
        var ct = TestContext.Current.CancellationToken;
        using var observer = new RequestObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], observer.Configure);

        // HttpClient omits the empty custom header when sending through TestServer.
        var response = await SendAsync(factory.Server, observer, "/api/products", HeaderName, [""], ct, ValidProduct, ApiKey);

        Assert.Equal((int)HttpStatusCode.BadRequest, response.Status);
        Assert.Equal(0, response.Commands);
        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((0L, 0L, 0L), await ReadCountsAsync(database, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-VALIDATE")]
    public async Task Given_an_invalid_payload_When_the_key_is_fresh_or_committed_Then_validation_precedes_key_lookup()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        var key = Guid.NewGuid().ToString();
        await using var database = await OpenDatabaseAsync(ct);

        using var invalidFirst = await SendCreateAsync(client, "Reading Lamp", -1m, ct, key);
        Assert.Equal(HttpStatusCode.BadRequest, invalidFirst.StatusCode);
        Assert.Equal((0L, 0L, 0L), await ReadCountsAsync(database, ct));
        using var initial = await SendCreateAsync(client, "Reading Lamp", 19.9m, ct, key);
        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);
        using var invalidReplay = await SendCreateAsync(client, "Reading\0Lamp", 19.9m, ct, key);
        Assert.Equal(HttpStatusCode.BadRequest, invalidReplay.StatusCode);
        Assert.Equal((1L, 1L, 0L), await ReadCountsAsync(database, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-AUTH")]
    public async Task Given_rejected_api_credentials_When_creating_with_any_key_state_Then_never_accesses_storage()
    {
        var ct = TestContext.Current.CancellationToken;
        using var observer = new RequestObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], observer.Configure);
        using var authenticated = CreateAuthenticatedClient(factory);
        using var anonymous = factory.CreateClient();
        using var unknown = Client(factory, OtherKey);
        observer.StartRequest();
        var committedKey = Guid.NewGuid().ToString();
        using var created = await SendCreateAsync(authenticated, "Reading Lamp", 19.9m, ct, committedKey);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(observer.Commands > 0);

        foreach (var (client, key) in new[]
        {
            (anonymous, committedKey),
            (anonymous, Guid.NewGuid().ToString()),
            (anonymous, "invalid"),
            (unknown, committedKey)
        })
        {
            observer.StartRequest();
            using var rejected = await SendCreateAsync(client, "Reading Lamp", 19.9m, ct, key);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            Assert.Equal("ApiKey", Assert.Single(rejected.Headers.WwwAuthenticate).Scheme);
            Assert.Empty(await rejected.Content.ReadAsStringAsync(ct));
            Assert.Equal(0, observer.Commands);
        }

        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((1L, 1L, 0L), await ReadCountsAsync(database, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-CONFLICT")]
    public async Task Given_a_committed_key_When_the_name_or_price_differs_Then_conflict_preserves_the_creation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        var key = Guid.NewGuid().ToString();
        using var original = await SendCreateAsync(client, "Reading Lamp", 19m, ct, key);
        Assert.Equal(HttpStatusCode.Created, original.StatusCode);
        var created = await ReadProductAsync(original, ct);

        foreach (var (name, price) in new[] { ("reading lamp", 19m), ("Reading Lamp", 20m) })
        {
            using var conflict = await SendCreateAsync(client, name, price, ct, key);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType?.MediaType);
            var problem = await conflict.Content.ReadAsStringAsync(ct);
            Assert.DoesNotContain(key, problem, StringComparison.Ordinal);
            Assert.DoesNotContain(created.Name, problem, StringComparison.Ordinal);
            Assert.Equal(created, await client.GetFromJsonAsync<Product>(original.Headers.Location, ct));
        }
        using var replay = await SendCreateAsync(client, "Reading Lamp", 19m, ct, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(created, await ReadProductAsync(replay, ct));
        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((1L, 1L, 0L), await ReadCountsAsync(database, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-COMPATIBILITY")]
    [Trait("Obligation", "PROD-09-COMMIT")]
    public async Task Given_equal_payloads_When_keys_are_distinct_or_absent_Then_each_creates_independently()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        string[][] keys =
        [
            [], [],
            ["fdfb963a-c1ba-4240-8252-cff9ef23a800"],
            ["fdfb963a-c1ba-4240-9252-cff9ef23a800"],
            ["fdfb963a-c1ba-4240-a252-cff9ef23a800"],
            ["fdfb963a-c1ba-4240-b252-cff9ef23a800"]
        ];
        var ids = new HashSet<int>();
        foreach (var key in keys)
        {
            using var response = await SendCreateAsync(client, "Reading Lamp", 19m, ct, key);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var product = await ReadProductAsync(response, ct);
            Assert.True(ids.Add(product.Id));
            Assert.EndsWith($"/api/products/{product.Id}", Assert.IsType<Uri>(response.Headers.Location).ToString());
        }

        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((6L, 4L, 0L), await ReadCountsAsync(database, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-REPLAY")]
    [Trait("Obligation", "PROD-09-RECOVERY")]
    public async Task Given_a_lost_response_When_replayed_after_restart_update_and_delete_Then_returns_the_receipt()
    {
        var ct = TestContext.Current.CancellationToken;
        var key = Guid.NewGuid().ToString();
        await using (var factory = CreateFactory())
        using (var client = CreateAuthenticatedClient(factory))
        using (var ignoredResponse = await SendCreateAsync(client, "Reading Lamp", 19m, ct, key))
        {
            Assert.Equal(HttpStatusCode.Created, ignoredResponse.StatusCode);
        }

        // The next host uses a rotated API credential and has no access to the first response.
        var rotated = NewKey();
        await using var restarted = CreateFactory([Digest(rotated)]);
        using var retry = Client(restarted, rotated);
        using var recovered = await SendCreateAsync(retry, "Reading Lamp", 19m, ct, key);
        Assert.Equal(HttpStatusCode.Created, recovered.StatusCode);
        var original = await ReadProductAsync(recovered, ct);
        Assert.Equal((1, "Reading Lamp", 19m), (original.Id, original.Name, original.Price));
        var location = Assert.IsType<Uri>(recovered.Headers.Location);
        using var initialRead = await retry.GetAsync(location, ct);
        var originalTag = Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(initialRead.Headers.ETag);
        using var update = new HttpRequestMessage(HttpMethod.Put, location)
        {
            Content = JsonContent.Create(new { name = "Updated Lamp", price = 29m })
        };
        update.Headers.IfMatch.Add(originalTag);
        using var updated = await retry.SendAsync(update, ct);
        Assert.Equal(HttpStatusCode.NoContent, updated.StatusCode);
        using var afterUpdate = await SendCreateAsync(retry, "Reading Lamp", 19m, ct, key);
        Assert.Equal(HttpStatusCode.Created, afterUpdate.StatusCode);
        Assert.Equal(original, await ReadProductAsync(afterUpdate, ct));
        Assert.Equal(location, afterUpdate.Headers.Location);
        using var updatedRead = await retry.GetAsync(location, ct);
        Assert.Equal(new Product(original.Id, "Updated Lamp", 29m), await ReadProductAsync(updatedRead, ct));
        var updatedTag = Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(updatedRead.Headers.ETag);
        using var delete = new HttpRequestMessage(HttpMethod.Delete, location);
        delete.Headers.IfMatch.Add(updatedTag);
        using var deleted = await retry.SendAsync(delete, ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        using var afterDelete = await SendCreateAsync(retry, "Reading Lamp", 19m, ct, key);

        Assert.Equal(HttpStatusCode.Created, afterDelete.StatusCode);
        Assert.Equal(original, await ReadProductAsync(afterDelete, ct));
        Assert.Equal(location, afterDelete.Headers.Location);
        using var absent = await retry.GetAsync(location, ct);
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((0L, 1L, 0L), await ReadCountsAsync(database, ct));
        Assert.Single(await ProductOutboxRows.ReadOutboxAsync(database, ct));
        await using var deletion = new NpgsqlCommand("""SELECT count(*) FROM "ProductDeletionOutbox" """, database);
        Assert.Equal(1L, Assert.IsType<long>(await deletion.ExecuteScalarAsync(ct)));
    }

    [Fact]
    [Trait("Obligation", "PROD-09-APPROVAL")]
    [Trait("Obligation", "PROD-09-COMPATIBILITY")]
    [Trait("Obligation", "PROD-09-REPLAY")]
    public async Task Given_approval_policy_changes_When_key_is_reused_Then_the_receipt_precedes_current_eligibility()
    {
        var ct = TestContext.Current.CancellationToken;
        var key = Guid.NewGuid().ToString();
        Product original;
        await using (var factory = CreateFactory())
        using (var client = CreateAuthenticatedClient(factory))
        using (var created = await SendCreateAsync(client, "Review Reading Lamp", 19m, ct, key))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            original = await ReadProductAsync(created, ct);
        }

        var submitter = NewKey();
        var approver = NewKey();
        await using var changedPolicy = CreateFactory([Digest(ApiKey)],
            customize: builder => builder.ConfigureAppConfiguration((_, configuration) =>
                AddPolicy(configuration, Digest(submitter), Digest(approver))));
        using var named = Client(changedPolicy, submitter);
        using var legacy = CreateAuthenticatedClient(changedPolicy);

        using var replay = await SendCreateAsync(named, "Review Reading Lamp", 19m, ct, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(original, await ReadProductAsync(replay, ct));
        using var conflict = await SendCreateAsync(legacy, "Review Reading Lamp", 29m, ct, key);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var unused = Guid.NewGuid().ToString();
        using var unsupported = await SendCreateAsync(named, "Review Reading Lamp", 19m, ct, unused);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        using var denied = await SendCreateAsync(legacy, "Review Reading Lamp", 19m, ct, unused);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await using var database = await OpenDatabaseAsync(ct);
        Assert.Equal((1L, 1L, 0L), await ReadCountsAsync(database, ct));

        using var submission = await SendCreateAsync(named, "Review Reading Lamp", 19m, ct);
        Assert.Equal(HttpStatusCode.Accepted, submission.StatusCode);
        Assert.True(submission.Headers.CacheControl?.NoStore);
        Assert.Equal((2L, 1L, 1L), await ReadCountsAsync(database, ct));
    }

    private static async Task<HttpResponseMessage> SendCreateAsync(
        HttpClient client, string name, decimal price, CancellationToken ct, params string[] keys)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/products")
        {
            Content = JsonContent.Create(new { name, price })
        };
        if (keys.Length > 0)
        {
            Assert.True(request.Headers.TryAddWithoutValidation(HeaderName, keys));
        }

        return await client.SendAsync(request, ct);
    }

    private static async Task<Product> ReadProductAsync(HttpResponseMessage response, CancellationToken ct) =>
        Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(ct));

    private static async Task<(long Products, long Receipts, long Submissions)> ReadCountsAsync(
        NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT (SELECT count(*) FROM "Products"),
                   (SELECT count(*) FROM "ProductCreationReceipts"),
                   (SELECT count(*) FROM "ProductApprovalSubmissions")
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }
}
