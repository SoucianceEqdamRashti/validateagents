using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

public sealed class ProductAuthenticationTests : ProductEndpointTest
{
    public static IEnumerable<TheoryDataRow<string, string, string, int, bool, bool>> AuthenticationScenarios()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AUTH-01.json");
        using var input = File.OpenRead(path);
        var scenarios = JsonSerializer.Deserialize<AuthenticationScenario[]>(input, JsonSerializerOptions.Web);
        if (scenarios is not { Length: > 0 })
        {
            throw new InvalidDataException("The AUTH-01 model fixture has no scenarios.");
        }

        foreach (var scenario in scenarios)
        {
            yield return new(scenario.Id, scenario.Endpoint, scenario.Credential, scenario.Status,
                scenario.ReachesHandler, scenario.CreatesProduct)
            {
                TestDisplayName = scenario.Id
            };
        }
    }

    [Theory]
    [MemberData(nameof(AuthenticationScenarios))]
    public async Task Given_model_scenario_When_requesting_products_Then_HTTP_and_database_match(
        string scenarioId, string endpoint, string credential, int status, bool reachesHandler, bool createsProduct)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await using var connection = new NpgsqlConnection(Database.GetConnectionString());
        await connection.OpenAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);

        using var request = endpoint switch
        {
            "create-product" => new HttpRequestMessage(HttpMethod.Post, "/api/products")
            {
                Content = JsonContent.Create(new { name = "  Reading Lamp  ", price = 19.95m })
            },
            "get-product" => new HttpRequestMessage(HttpMethod.Get, $"/api/products/{seeded.Id}"),
            _ => throw new InvalidDataException($"Unknown endpoint for {scenarioId}.")
        };
        AddCredential(request, credential, scenarioId);

        using var response = await client.SendAsync(request, cancellationToken);
        var after = await ReadProductStateAsync(connection, cancellationToken);
        Assert.Equal(status, (int)response.StatusCode);

        if (!reachesHandler)
        {
            await AssertAuthenticationChallengeAsync(response, cancellationToken);
        }

        if (createsProduct)
        {
            var created = Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(cancellationToken));
            Assert.True(created.Id > seeded.Id);
            Assert.Equal("Reading Lamp", created.Name);
            Assert.Equal(19.95m, created.Price);
            var location = Assert.IsType<Uri>(response.Headers.Location);
            Assert.EndsWith($"/api/products/{created.Id}", location.ToString(), StringComparison.Ordinal);
            Assert.Equal([.. before.Products, created], after.Products);
        }
        else
        {
            Assert.Equal(before.Products, after.Products);
            Assert.Equal(before.Sequence, after.Sequence);
            if (reachesHandler)
            {
                Assert.Equal(seeded, await response.Content.ReadFromJsonAsync<Product>(cancellationToken));
            }
        }
    }

    [Fact]
    public async Task Given_empty_allowlist_When_reading_products_Then_request_is_denied_and_health_stays_public()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = CreateFactory(configureApiKey: false);
        using var client = CreateAuthenticatedClient(factory);
        using var products = await client.GetAsync("/api/products/1", cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, products.StatusCode);
        await AssertAuthenticationChallengeAsync(products, cancellationToken);

        client.DefaultRequestHeaders.Clear();
        using var health = await client.GetAsync("/health", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    private void AddCredential(HttpRequestMessage request, string credential, string scenarioId)
    {
        if (credential == "missing")
        {
            return;
        }

        var unrecognizedKey = (ApiKey[0] == '0' ? '1' : '0') + ApiKey[1..];
        string[] values = credential switch
        {
            "valid" => [ApiKey],
            "unrecognized" => [unrecognizedKey],
            "empty" => [string.Empty],
            "whitespace" => ["   "],
            "malformed" => ["not-a-hex-token"],
            "duplicate" => [ApiKey, unrecognizedKey],
            "comma-joined" => [$"{ApiKey},{unrecognizedKey}"],
            _ => throw new InvalidDataException($"Unknown credential case for {scenarioId}.")
        };
        Assert.True(request.Headers.TryAddWithoutValidation("x-api-key", values));
    }

    private static async Task AssertAuthenticationChallengeAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var challenges = response.Headers.WwwAuthenticate.ToArray();
        Assert.True(challenges.Length == 1 && challenges[0].Scheme == "ApiKey" &&
            challenges[0].Parameter is null, "Expected exactly the ApiKey challenge.");
        Assert.True(response.Content.Headers.ContentType is null, "Expected no content type on the challenge.");
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        Assert.True(body.Length == 0, "Expected an empty authentication challenge.");
    }

    private static async Task<Product> SeedProductAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO "Products" ("Name", "Price") VALUES ('Seeded Lamp', 12.50) RETURNING "Id"
            """,
            connection);
        var id = Assert.IsType<int>(await command.ExecuteScalarAsync(cancellationToken));
        return new Product(id, "Seeded Lamp", 12.50m);
    }

    private static async Task<ProductState> ReadProductStateAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT "Id", "Name", "Price" FROM "Products" ORDER BY "Id";
            SELECT last_value, is_called FROM "Products_Id_seq";
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var products = new List<Product>();
        while (await reader.ReadAsync(cancellationToken))
        {
            products.Add(new Product(reader.GetInt32(0), reader.GetString(1), reader.GetDecimal(2)));
        }

        Assert.True(await reader.NextResultAsync(cancellationToken));
        Assert.True(await reader.ReadAsync(cancellationToken));
        return new ProductState(products, (reader.GetInt64(0), reader.GetBoolean(1)));
    }

    private sealed record AuthenticationScenario(string Id, string Endpoint, string Credential, int Status,
        bool ReachesHandler, bool CreatesProduct);

    private sealed record ProductState(List<Product> Products, (long LastValue, bool IsCalled) Sequence);
}
