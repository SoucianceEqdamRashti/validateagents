using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

public abstract class ProductEndpointTest : IAsyncLifetime
{
    protected PostgreSqlContainer Database { get; } = new PostgreSqlBuilder("postgres:17-alpine").Build();
    protected string ApiKey { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public async ValueTask InitializeAsync() =>
        await Database.StartAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => Database.DisposeAsync();

    protected WebApplicationFactory<Program> CreateFactory(bool configureApiKey = true) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Products"] = Database.GetConnectionString(),
                    ["Authentication:ApiKey:KeyHashes:0"] = configureApiKey
                        ? Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(ApiKey)))
                        : null
                })));

    protected HttpClient CreateAuthenticatedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", ApiKey);
        return client;
    }

    protected sealed record Product(int Id, string Name, decimal Price);
}

public sealed class ProductPersistenceTests : ProductEndpointTest
{
    [Fact]
    public async Task Health_returns_ok_when_postgres_is_available()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Create_returns_location_and_product_can_be_read_after_restart()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Uri location;
        Product created;

        await using (var factory = CreateFactory())
        using (var client = CreateAuthenticatedClient(factory))
        {
            using var response = await client.PostAsJsonAsync(
                "/api/products", new { name = "Desk Lamp", price = 19.95m }, cancellationToken);

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            created = Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(cancellationToken));
            Assert.True(created.Id > 0);
            Assert.Equal("Desk Lamp", created.Name);
            Assert.Equal(19.95m, created.Price);
            location = Assert.IsType<Uri>(response.Headers.Location);
            Assert.EndsWith($"/api/products/{created.Id}", location.ToString());
        }

        await using var restartedFactory = CreateFactory();
        using var restartedClient = CreateAuthenticatedClient(restartedFactory);
        Assert.Equal(created, await restartedClient.GetFromJsonAsync<Product>(location, cancellationToken));

        await using var connection = new NpgsqlConnection(Database.GetConnectionString());
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """SELECT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%InitialProducts')""",
            connection);
        Assert.True(Assert.IsType<bool>(await command.ExecuteScalarAsync(cancellationToken)));
    }
}

public sealed class ProductValidationTests : ProductEndpointTest
{
    [Theory]
    [InlineData(" ", 10)]
    [InlineData("Desk Lamp", -1)]
    public async Task Create_rejects_invalid_product(string name, int price)
    {
        await using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);
        using var response = await client.PostAsJsonAsync(
            "/api/products", new { name, price }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}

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
}

public sealed class ProductOpenApiTests : ProductEndpointTest
{
    [Fact]
    public async Task OpenApi_documents_API_key_requirement_for_both_product_operations()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var body = await client.GetStreamAsync("/openapi/v1.json", cancellationToken);
        using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("ApiKey");
        Assert.Equal("apiKey", scheme.GetProperty("type").GetString());
        Assert.Equal("header", scheme.GetProperty("in").GetString());
        Assert.Equal("X-API-Key", scheme.GetProperty("name").GetString());

        var paths = root.GetProperty("paths");
        var create = paths.GetProperty("/api/products").GetProperty("post");
        var lookup = paths.GetProperty("/api/products/{id}").GetProperty("get");
        Assert.Equal("CreateProduct", create.GetProperty("operationId").GetString());
        Assert.Equal("GetProductById", lookup.GetProperty("operationId").GetString());
        Assert.True(create.GetProperty("security")[0].TryGetProperty("ApiKey", out _));
        Assert.True(lookup.GetProperty("security")[0].TryGetProperty("ApiKey", out _));
        Assert.False(root.TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/version").GetProperty("get").TryGetProperty("security", out _));
    }
}
