using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductBulkUpdateTests
{
    [Fact]
    [Trait("Obligation", "PROD-07-ISOLATION")]
    public async Task Denied_credentials_challenge_before_bulk_validation_or_protected_database_access()
    {
        var ct = TestContext.Current.CancellationToken;
        using var observer = new RequestObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], observer.Configure);
        using var denied = factory.CreateClient();
        using var authorized = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var product = await SeedProductAsync(inspector, ct);
        var before = await ReadAsync(authorized, product.Id, ct);
        var validJson = JsonSerializer.Serialize(new
        {
            updates = new[] { new BatchItem(product.Id, before.Tag, "Forbidden replacement", 22m) }
        }, JsonSerializerOptions.Web);

        foreach (var (body, key) in new (string, string?)[]
        {
            ("{\"updates\":", null), (validJson, null), ("{\"updates\":[]}", OtherKey), (validJson, OtherKey)
        })
        {
            observer.StartRequest();
            using var request = new HttpRequestMessage(HttpMethod.Put, BulkPath)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            if (key is not null)
                request.Headers.Add("X-API-Key", key);
            using var response = await denied.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("ApiKey", Assert.Single(response.Headers.WwwAuthenticate).ToString());
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(ct));
            Assert.Equal(0, observer.Commands);
        }

        Assert.Equal(before, await ReadAsync(authorized, product.Id, ct));
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-07-SHAPE")]
    [Trait("Obligation", "PROD-07-VALIDATION")]
    public async Task Malformed_duplicate_and_invalid_items_are_rejected_without_writing_any_member()
    {
        var ct = TestContext.Current.CancellationToken;
        using var observer = new RequestObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], observer.Configure);
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = await SeedProductAsync(inspector, ct);
        var second = await SeedProductAsync(inspector, ct);
        var firstBefore = await ReadAsync(client, first.Id, ct);
        var secondBefore = await ReadAsync(client, second.Id, ct);
        var valid = new BatchItem(first.Id, firstBefore.Tag, "Should not commit", 23m);
        (BatchItem Item, string Field)[] invalidItems =
        [
            (valid with { Name = "Duplicate target" }, "id"),
            (new(0, secondBefore.Tag, "Zero ID", 25m), "id"),
            (new(-1, secondBefore.Tag, "Negative ID", 25m), "id"),
            (new(second.Id, secondBefore.Tag, "   ", 25m), "name"),
            (new(second.Id, secondBefore.Tag, new string('x', 201), 25m), "name"),
            (new(second.Id, secondBefore.Tag, "Embedded\0character", 25m), "name"),
            (new(second.Id, secondBefore.Tag, "Negative price", -0.01m), "price"),
            (new(second.Id, "*", "Wildcard", 25m), "expectedVersion"),
            (new(second.Id, "unquoted", "Malformed version", 25m), "expectedVersion"),
            (new(second.Id, "\"open", "Missing closing quote", 25m), "expectedVersion"),
            (new(second.Id, "close\"", "Missing opening quote", 25m), "expectedVersion"),
            (new(second.Id, "\"control\tcharacter\"", "Invalid tag content", 25m), "expectedVersion"),
            (new(second.Id, $"W/{secondBefore.Tag}", "Weak version", 25m), "expectedVersion"),
            (new(second.Id, $"{secondBefore.Tag}, {firstBefore.Tag}", "A list is not one version", 25m), "expectedVersion")
        ];
        foreach (var (invalid, field) in invalidItems)
        {
            observer.StartRequest();
            using var response = await SendBulkAsync(client, [valid, invalid], ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, observer.Commands);
            await AssertValidationFieldAsync(response, $"updates[1].{field}", ct);
        }

        observer.StartRequest();
        using (var missingPrice = await client.PutAsJsonAsync(BulkPath, new
        {
            updates = new[] { new { id = second.Id, expectedVersion = secondBefore.Tag, name = "Missing price" } }
        }, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingPrice.StatusCode);
            Assert.Equal(0, observer.Commands);
            await AssertValidationFieldAsync(missingPrice, "updates[0].price", ct);
        }

        observer.StartRequest();
        using (var nullItem = await client.PutAsJsonAsync(BulkPath, new { updates = new BatchItem?[] { null } }, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, nullItem.StatusCode);
            Assert.Equal(0, observer.Commands);
            await AssertValidationFieldAsync(nullItem, "updates[0]", ct);
        }

        foreach (var malformed in new[] { "{}", """{"updates":null}""",
                     """{"updates":[]}""", """{"updates":[{"id":1}]}""", """{"updates":[""" })
        {
            using var content = new StringContent(malformed, Encoding.UTF8, "application/json");
            observer.StartRequest();
            using var response = await client.PutAsync(BulkPath, content, ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, observer.Commands);
        }

        Assert.Equal(firstBefore, await ReadAsync(client, first.Id, ct));
        Assert.Equal(secondBefore, await ReadAsync(client, second.Id, ct));
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }

    private static async Task<string> AssertValidationFieldAsync(HttpResponseMessage response, string field, CancellationToken ct)
    {
        using var details = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var error = Assert.Single(details.RootElement.GetProperty("errors").EnumerateObject());
        Assert.Equal(field, error.Name);
        var message = Assert.IsType<string>(Assert.Single(error.Value.EnumerateArray()).GetString());
        Assert.False(string.IsNullOrWhiteSpace(message));
        return message;
    }

    [Fact]
    [Trait("Obligation", "PROD-07-CONFLICT")]
    public async Task Empty_opaque_etag_is_well_formed_but_never_matches_a_product_version()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var product = await SeedProductAsync(inspector, ct);
        var original = await ReadAsync(client, product.Id, ct);

        using var response = await SendBulkAsync(client, [new(product.Id, "\"\"", "Rejected replacement", 1m)], ct);

        await AssertTargetProblemAsync(response, HttpStatusCode.PreconditionFailed, 0, product.Id, ct);
        Assert.Equal(original, await ReadAsync(client, product.Id, ct));
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }

    [Fact]
    [Trait("Obligation", "PROD-07-SHAPE")]
    public async Task Configured_batch_limit_is_inclusive_and_rejects_the_next_size_before_any_write()
    {
        var ct = TestContext.Current.CancellationToken;
        using var observer = new RequestObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], observer.Configure).WithWebHostBuilder(builder =>
            builder.UseSetting("Products:BulkUpdate:MaxProducts", "2"));
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var items = new BatchItem[3];
        for (var index = 0; index < items.Length; index++)
        {
            var product = await SeedProductAsync(inspector, ct);
            var (_, tag) = await ReadAsync(client, product.Id, ct);
            items[index] = new BatchItem(product.Id, tag, "Configured boundary", 5m);
        }

        observer.StartRequest();
        using var oversized = await SendBulkAsync(client, items, ct);
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
        Assert.Equal(0, observer.Commands);
        var reason = await AssertValidationFieldAsync(oversized, "updates", ct);
        Assert.Contains("1 and 2", reason, StringComparison.Ordinal);
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
        foreach (var item in items)
            Assert.Equal(item.ExpectedVersion, (await ReadAsync(client, item.Id, ct)).Tag);

        using var atLimit = await SendBulkAsync(client, items[..2], ct);
        Assert.Equal(HttpStatusCode.OK, atLimit.StatusCode);
        Assert.Equal(items[..2].Select(item => item.Id), (await ReadOutboxAsync(inspector, ct)).Select(row => row.ProductId));
        Assert.Equal(items[2].ExpectedVersion, (await ReadAsync(client, items[2].Id, ct)).Tag);
    }

    [Theory]
    [InlineData(null, 50)]
    [InlineData("100", 100)]
    [Trait("Obligation", "PROD-07-SHAPE")]
    public async Task Default_and_maximum_supported_limits_allow_the_boundary_but_reject_one_more(
        string? configuration, int limit)
    {
        var ct = TestContext.Current.CancellationToken;
        using var observer = new RequestObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], observer.Configure).WithWebHostBuilder(builder =>
        {
            if (configuration is not null)
                builder.UseSetting("Products:BulkUpdate:MaxProducts", configuration);
        });
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var items = Enumerable.Range(1, limit + 1)
            .Select(id => new BatchItem(id, "\"synthetic-expected-version\"", "Valid input", 1m)).ToArray();

        observer.StartRequest();
        using var oversized = await SendBulkAsync(client, items, ct);
        Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
        Assert.Equal(0, observer.Commands);
        using var acceptedShape = await SendBulkAsync(client, items[..limit], ct);
        await AssertTargetProblemAsync(acceptedShape, HttpStatusCode.NotFound, index: 0, productId: 1, ct);
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [Trait("Obligation", "PROD-07-SHAPE")]
    public async Task Host_rejects_an_unsupported_configured_limit(string limit)
    {
        await using var factory = CreateFactory().WithWebHostBuilder(builder =>
            builder.UseSetting("Products:BulkUpdate:MaxProducts", limit));
        var invalid = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("MaxProducts", invalid.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Obligation", "PROD-07-NOTFOUND")]
    [Trait("Obligation", "PROD-07-CONFLICT")]
    public async Task Missing_or_stale_later_member_rejects_the_whole_batch_with_target_details(bool missing)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var first = await SeedProductAsync(inspector, ct);
        var second = await SeedProductAsync(inspector, ct);
        var firstBefore = await ReadAsync(client, first.Id, ct);
        var secondBefore = await ReadAsync(client, second.Id, ct);
        var rejectingId = missing ? int.MaxValue : second.Id;

        using var response = await SendBulkAsync(client,
            [new(first.Id, firstBefore.Tag, "Should remain unchanged", 10m), new(rejectingId, firstBefore.Tag, "Rejected", 10m)], ct);
        await AssertTargetProblemAsync(response, missing ? HttpStatusCode.NotFound : HttpStatusCode.PreconditionFailed,
            index: 1, productId: rejectingId, ct);
        Assert.Equal(firstBefore, await ReadAsync(client, first.Id, ct));
        Assert.Equal(secondBefore, await ReadAsync(client, second.Id, ct));
        using var absent = await client.GetAsync($"/api/products/{int.MaxValue}", ct);
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Obligation", "PROD-07-NOTFOUND")]
    [Trait("Obligation", "PROD-07-CONFLICT")]
    public async Task Mixed_target_failures_report_the_first_in_input_order(bool missingFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(ct);
        var product = await SeedProductAsync(inspector, ct);
        var original = await ReadAsync(client, product.Id, ct);
        var missing = new BatchItem(int.MaxValue, original.Tag, "Missing target", 10m);
        var stale = new BatchItem(product.Id, "\"stale\"", "Stale target", 11m);

        using var response = await SendBulkAsync(client, missingFirst ? [missing, stale] : [stale, missing], ct);

        await AssertTargetProblemAsync(response, missingFirst ? HttpStatusCode.NotFound : HttpStatusCode.PreconditionFailed,
            index: 0, productId: missingFirst ? missing.Id : stale.Id, ct);
        Assert.Equal(original, await ReadAsync(client, product.Id, ct));
        Assert.Empty(await ReadOutboxAsync(inspector, ct));
    }
}
