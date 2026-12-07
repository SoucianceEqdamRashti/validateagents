using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Xunit;

public sealed class ProductPersistenceTests : ProductEndpointTest
{
    private const string IncomingTraceId = "15f700a7195b4ca595696c9cc805d17c";

    [Theory]
    [InlineData("incoming")]
    [InlineData("absent")]
    [InlineData("malformed")]
    [InlineData("zero-trace-id")]
    public async Task Given_request_context_When_a_product_is_created_Then_logs_contain_a_safe_trace_and_product_id(
        string scenario)
    {
        const string productName = "private-create-payload";
        var traceParent = scenario switch
        {
            "incoming" => "00-" + IncomingTraceId + "-10f8c7c40cf04a26-01",
            "absent" => null,
            "malformed" => "malformed-private-header",
            "zero-trace-id" => "00-00000000000000000000000000000000-10f8c7c40cf04a26-01",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var cancellationToken = TestContext.Current.CancellationToken;
        using var logs = new ProductOperationLogObserver();
        await using var factory = CreateFactory([Digest(ApiKey)], logs.Configure);
        using var client = CreateAuthenticatedClient(factory);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/products")
        {
            Content = JsonContent.Create(new { name = productName, price = 3m })
        };
        if (traceParent is not null)
        {
            Assert.True(request.Headers.TryAddWithoutValidation("traceparent", traceParent));
        }

        using var response = await client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var product = Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(cancellationToken));
        var created = Assert.Single(logs.Snapshot, entry => entry.Name == "ProductCreated");
        Assert.Equal(product.Id, Assert.IsType<int>(created.Fields["ProductId"]));
        var traceId = Assert.IsType<string>(created.Fields["TraceId"]);
        Assert.Matches("^[0-9a-f]{32}$", traceId);
        Assert.NotEqual(new string('0', 32), traceId);
        if (scenario == "incoming")
        {
            Assert.Equal(IncomingTraceId, traceId);
        }

        Assert.DoesNotContain(productName, created.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiKey, created.Message, StringComparison.Ordinal);
        if (traceParent is not null)
        {
            Assert.DoesNotContain(traceParent, created.Message, StringComparison.Ordinal);
        }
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

        await using var connection = CreateDatabaseConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """SELECT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%InitialProducts')""",
            connection);
        Assert.True(Assert.IsType<bool>(await command.ExecuteScalarAsync(cancellationToken)));
    }
}
