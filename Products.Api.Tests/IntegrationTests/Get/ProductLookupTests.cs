using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed class ProductLookupTests : ProductEndpointTest
{
    [Fact]
    public async Task Get_returns_problem_details_for_missing_product()
    {
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        using var response = await client.GetAsync("/api/products/1", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    [Trait("Obligation", "PROD-02-HEAD-AVAILABLE")]
    [Trait("Obligation", "PROD-02-HEAD-ETAG")]
    [Trait("Obligation", "PROD-02-HEAD-EMPTY")]
    public async Task Head_returns_the_current_strong_tag_without_a_body()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        using var created = await client.PostAsJsonAsync("/api/products", new { name = "Lookup", price = 3 }, cancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = Assert.IsType<Uri>(created.Headers.Location, exactMatch: false);

        using var get = await client.GetAsync(location, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Head, location);
        using var head = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.NotNull(head.Headers.ETag);
        Assert.False(head.Headers.ETag.IsWeak);
        Assert.Equal(get.Headers.ETag, head.Headers.ETag);
        Assert.True(head.Headers.CacheControl?.NoStore);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync(cancellationToken));
    }

    [Fact]
    [Trait("Obligation", "PROD-02-HEAD-NOTFOUND")]
    [Trait("Obligation", "PROD-02-HEAD-EMPTY")]
    public async Task Head_returns_empty_not_found_for_missing_or_deleted_products()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        using var created = await client.PostAsJsonAsync("/api/products", new { name = "Lookup", price = 3 }, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = Assert.IsType<Uri>(created.Headers.Location, exactMatch: false);
        using var get = await client.GetAsync(location, ct);
        Assert.NotNull(get.Headers.ETag);
        using var delete = new HttpRequestMessage(HttpMethod.Delete, location);
        delete.Headers.IfMatch.Add(get.Headers.ETag);
        using var deleted = await client.SendAsync(delete, ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        foreach (var path in new[] { location.OriginalString, "/api/products/2147483647" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, path);
            using var response = await client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Null(response.Headers.ETag);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync(ct));
        }
    }

    [Fact]
    [Trait("Obligation", "PROD-02-HEAD-AUTH")]
    [Trait("Obligation", "PROD-02-HEAD-EMPTY")]
    public async Task Head_rejects_missing_and_invalid_credentials_without_disclosing_availability()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var authorized = CreateAuthenticatedClient(factory);
        using var anonymous = factory.CreateClient();
        using var created = await authorized.PostAsJsonAsync("/api/products", new { name = "Lookup", price = 3 }, ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = Assert.IsType<Uri>(created.Headers.Location, exactMatch: false);

        foreach (var path in new[] { location.OriginalString, "/api/products/2147483647" })
        {
            foreach (var key in new[] { null, new string('0', 64) })
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, path);
                if (key is not null)
                {
                    request.Headers.Add("X-API-Key", key);
                }

                using var response = await anonymous.SendAsync(request, ct);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                Assert.Equal("ApiKey", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
                Assert.Null(response.Headers.ETag);
                Assert.Empty(await response.Content.ReadAsByteArrayAsync(ct));
            }
        }
    }

    [Fact]
    public async Task OpenApi_documents_head_authentication_and_empty_responses()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var document = await client.GetFromJsonAsync<JsonDocument>("/openapi/v1.json", ct);
        Assert.NotNull(document);
        var head = document.RootElement.GetProperty("paths").GetProperty("/api/products/{id}").GetProperty("head");
        Assert.True(head.GetProperty("security")[0].TryGetProperty("ApiKey", out _));
        Assert.False(head.TryGetProperty("requestBody", out _));

        var responses = head.GetProperty("responses");
        foreach (var statusCode in new[] { "200", "401", "404" })
        {
            Assert.False(responses.GetProperty(statusCode).TryGetProperty("content", out _));
        }

        var tag = responses.GetProperty("200").GetProperty("headers").GetProperty("ETag");
        Assert.Equal("string", tag.GetProperty("schema").GetProperty("type").GetString());
        Assert.Contains("Strong", tag.GetProperty("description").GetString(), StringComparison.OrdinalIgnoreCase);
    }
}
