using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Xunit;

public sealed class ProductAuthenticationContractTests : ProductAuthenticationTest
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Given_invalid_json_When_create_is_denied_or_authorized_Then_authentication_precedes_binding(
        string environment)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        await using var factory = CreateFactory(DigestsFor("a"), observer.Configure, environment);
        using var client = factory.CreateClient();
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        const string invalidJson = """{"name":""";

        using var denied = await PostInvalidJsonAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var challenge = Assert.Single(denied.Headers.WwwAuthenticate);
        Assert.Equal("ApiKey", challenge.Scheme);
        Assert.Null(challenge.Parameter);
        Assert.Null(denied.Content.Headers.ContentType);
        Assert.True((await denied.Content.ReadAsByteArrayAsync(cancellationToken)).Length == 0,
            "Expected an empty authentication challenge body.");
        Assert.Equal(0, observer.Commands);

        using var authorized = await PostInvalidJsonAsync(ApiKey);
        Assert.Equal(HttpStatusCode.BadRequest, authorized.StatusCode);
        Assert.Equal(0, observer.Commands);
        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);

        async Task<HttpResponseMessage> PostInvalidJsonAsync(string? key)
        {
            observer.StartRequest();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/products")
            {
                Content = new StringContent(invalidJson, Encoding.UTF8, "application/json")
            };
            if (key is not null)
            {
                request.Headers.Add("X-API-Key", key);
            }

            return await client.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task Given_empty_allowlist_When_calling_routes_Then_public_routes_stay_anonymous_and_products_deny()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        await using var factory = CreateFactory([], observer.Configure, environment: "Production");
        var server = factory.Server;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        await AssertBothRoutesDeniedAsync(server, observer, seeded, ApiKey, cancellationToken);
        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);

        var health = await SendAsync(server, observer, "/health", "X-API-Key", [], cancellationToken);
        Assert.Equal(200, health.Status);
        Assert.Equal(0, health.Challenges.Count);
        var version = await SendAsync(server, observer, "/version", "X-API-Key", [], cancellationToken);
        Assert.Equal(200, version.Status);
        Assert.Equal(0, version.Challenges.Count);
        using var document = JsonDocument.Parse(version.Body);
        var commitSha = Assert.Single(document.RootElement.EnumerateObject());
        Assert.Equal("commitSha", commitSha.Name);
        Assert.Equal(JsonValueKind.String, commitSha.Value.ValueKind);

        var openApi = await SendAsync(server, observer, "/openapi/v1.json", "X-API-Key", [], cancellationToken);
        Assert.Equal(404, openApi.Status);
        Assert.Equal(0, openApi.Challenges.Count);
    }

    [Fact]
    public async Task Given_overlapping_keys_When_restarting_with_the_new_digest_Then_only_the_new_key_remains_authorized()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var overlapObserver = new RequestObserver();
        var afterOverlap = await UseOverlappingKeysAsync();

        var restartedObserver = new RequestObserver();
        await using var restarted = CreateFactory(DigestsFor("b"), restartedObserver.Configure);
        var restartedServer = restarted.Server;
        await using var restartedConnection = await OpenDatabaseAsync(cancellationToken);
        var afterStartup = await ReadProductStateAsync(restartedConnection, cancellationToken);
        AssertStorage(afterOverlap.State, afterStartup, [], sequenceDelta: 0);

        await AssertBothRoutesDeniedAsync(restartedServer, restartedObserver, afterOverlap.Seeded, ApiKey,
            cancellationToken);
        AssertStorage(afterStartup, await ReadProductStateAsync(restartedConnection, cancellationToken), [],
            sequenceDelta: 0);
        var created = await AssertBothRoutesAuthorizedAsync(restartedServer, restartedObserver, afterOverlap.Seeded,
            KeyB, cancellationToken);
        AssertStorage(afterStartup, await ReadProductStateAsync(restartedConnection, cancellationToken), [created], 1);

        async Task<(Product Seeded, ProductState State)> UseOverlappingKeysAsync()
        {
            await using var overlap = CreateFactory(DigestsFor("a+b"), overlapObserver.Configure);
            var server = overlap.Server;
            await using var connection = await OpenDatabaseAsync(cancellationToken);
            var seeded = await SeedProductAsync(connection, cancellationToken);
            var before = await ReadProductStateAsync(connection, cancellationToken);
            var first = await AssertBothRoutesAuthorizedAsync(server, overlapObserver, seeded, ApiKey, cancellationToken);
            var second = await AssertBothRoutesAuthorizedAsync(server, overlapObserver, seeded, KeyB, cancellationToken);
            var after = await ReadProductStateAsync(connection, cancellationToken);
            AssertStorage(before, after, [first, second], sequenceDelta: 2);
            return (seeded, after);
        }
    }

    [Fact]
    public async Task Given_mixed_digest_formats_When_requesting_products_Then_only_the_supported_digest_grants_access()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        await using var factory = CreateFactory(
            [Digest(ApiKey), Digest(KeyB).ToUpperInvariant(), new string('g', 64)], observer.Configure);
        var server = factory.Server;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);

        await AssertBothRoutesDeniedAsync(server, observer, seeded, KeyB, cancellationToken);
        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);
        var created = await AssertBothRoutesAuthorizedAsync(server, observer, seeded, ApiKey, cancellationToken);
        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [created], sequenceDelta: 1);
    }

    [Fact]
    public async Task Given_repeated_configured_digest_When_using_its_key_Then_both_routes_remain_authorized()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        var digest = Digest(ApiKey);
        await using var factory = CreateFactory([digest, digest], observer.Configure);
        var server = factory.Server;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);

        var created = await AssertBothRoutesAuthorizedAsync(server, observer, seeded, ApiKey, cancellationToken);

        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [created], sequenceDelta: 1);
    }

    [Fact]
    public async Task Given_allowlisted_digests_for_invalid_credential_shapes_When_authorizing_Then_shape_still_matters()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver();
        var valid = $"09af{ApiKey[4..]}";
        string[] invalid =
        [
            Token("hex63"), Token("hex65"), Token("uppercase64"), Token("non-ascii64"),
            Token("embedded-space64"), $"/{ApiKey[1..]}", $":{ApiKey[1..]}", "`" + ApiKey[1..], Token("non-hex64")
        ];
        await using var factory = CreateFactory([Digest(valid), .. invalid.Select(Digest)], observer.Configure);
        var server = factory.Server;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        var path = $"/api/products/{seeded.Id}";

        AssertFound(await SendAsync(server, observer, path, "X-API-Key", [valid], cancellationToken), seeded);
        foreach (var value in invalid)
        {
            AssertDenied(await SendAsync(server, observer, path, "X-API-Key", [value], cancellationToken));
        }

        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), [], sequenceDelta: 0);
    }

    [Fact]
    public async Task Given_denied_credentials_When_application_logs_requests_Then_logs_omit_credentials_and_reasons()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var observer = new RequestObserver(captureMessages: true);
        await using var factory = CreateFactory(DigestsFor("a"), observer.Configure);
        var server = factory.Server;
        var malformed = Token("non-hex64");
        string[] witnesses =
        [
            malformed, OtherKey, ApiKey, "X-API-Key=", "X-API-Key:", "malformed", "unrecognized",
            "missing key", "unknown key", "invalid key", "not allowlisted",
            "missing-key", "unknown-key", "invalid-key", "not-allowlisted"
        ];
        string[][] deniedCredentials = [[], [malformed], [OtherKey]];
        (string Path, byte[]? Json)[] requests = [("/api/products/1", null), ("/api/products", ValidProduct)];
        string[]? commonAuthenticationEvents = null;
        foreach (var request in requests)
        {
            foreach (var values in deniedCredentials)
            {
                var previous = observer.Messages.Count();
                var response = await SendAsync(server, observer, request.Path, "X-API-Key", values,
                    cancellationToken, request.Json);
                AssertDenied(response);
                Assert.False(response.Headers.Any(header =>
                        header.Key.Equals("X-API-Key", StringComparison.OrdinalIgnoreCase) ||
                        ContainsDenialDetail(header.Key) ||
                        header.Value.Any(value => value is not null && ContainsDenialDetail(value))),
                    "All denial response headers must omit credential material and denial reasons.");

                var captured = observer.Messages.Skip(previous).ToArray();
                Assert.False(captured.Any(ContainsDenialDetail),
                    "Application logs must omit authentication credential material, headers, and denial reasons.");
                var authenticationEvents = captured
                    .Where(message => message.StartsWith("AuthenticationScheme: ", StringComparison.Ordinal))
                    .ToArray();
                Assert.True(authenticationEvents.Contains("AuthenticationScheme: ApiKey was challenged.",
                        StringComparer.Ordinal),
                    "Expected the logging observer to see the application challenge event for every denial.");
                commonAuthenticationEvents ??= authenticationEvents;
                Assert.True(authenticationEvents.SequenceEqual(commonAuthenticationEvents, StringComparer.Ordinal),
                    "Authentication log events should be the same across denial causes and protected routes.");
            }
        }

        bool ContainsDenialDetail(string value) => witnesses.Any(witness =>
            value.Contains(witness, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task AssertBothRoutesDeniedAsync(TestServer server, RequestObserver observer, Product product,
        string key, CancellationToken cancellationToken)
    {
        AssertDenied(await SendAsync(server, observer, $"/api/products/{product.Id}", "X-API-Key", [key],
            cancellationToken));
        AssertDenied(await SendAsync(server, observer, "/api/products", "X-API-Key", [key],
            cancellationToken, ValidProduct));
    }

    private static async Task<Product> AssertBothRoutesAuthorizedAsync(TestServer server, RequestObserver observer,
        Product product, string key, CancellationToken cancellationToken)
    {
        AssertFound(await SendAsync(server, observer, $"/api/products/{product.Id}", "X-API-Key", [key],
            cancellationToken), product);
        return AssertCreated(await SendAsync(server, observer, "/api/products", "X-API-Key", [key],
            cancellationToken, ValidProduct));
    }
}
