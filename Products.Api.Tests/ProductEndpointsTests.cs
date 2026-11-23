using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

public abstract class ProductEndpointTest : IAsyncLifetime
{
    protected PostgreSqlContainer Database { get; } = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public async ValueTask InitializeAsync() =>
        await Database.StartAsync(TestContext.Current.CancellationToken);

    public ValueTask DisposeAsync() => Database.DisposeAsync();

    protected WebApplicationFactory<Program> CreateFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Products"] =
                        Database.GetConnectionString()
                })));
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
        using (var client = factory.CreateClient())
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
        using var restartedClient = restartedFactory.CreateClient();
        Assert.Equal(created, await restartedClient.GetFromJsonAsync<Product>(location, cancellationToken));

        await using var connection = new NpgsqlConnection(Database.GetConnectionString());
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """SELECT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%InitialProducts')""",
            connection);
        Assert.True(Assert.IsType<bool>(await command.ExecuteScalarAsync(cancellationToken)));
    }

    public sealed record Product(int Id, string Name, decimal Price);
}

public sealed class ProductValidationTests : ProductEndpointTest
{
    [Theory]
    [InlineData(" ", 10)]
    [InlineData("Desk Lamp", -1)]
    public async Task Create_rejects_invalid_product(string name, int price)
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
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
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/products/1", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}

public sealed class ProductOpenApiTests : ProductEndpointTest
{
    [Fact]
    public async Task OpenApi_documents_both_product_operations()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var document = await client.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Contains("CreateProduct", document);
        Assert.Contains("GetProductById", document);
    }
}
