using System.Text.Json;
using Xunit;

public sealed class ProductAuthenticationTests : ProductAuthenticationTest
{
    public static IEnumerable<TheoryDataRow<string, string, string, int, bool, bool>> AuthenticationScenarios()
    {
        var scenarios = ReadFixture<AuthenticationScenario[]>("AUTH-01.json");
        if (scenarios.Length == 0)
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
        var observer = new RequestObserver();
        await using var factory = CreateFactory(DigestsFor("a"), observer.Configure);
        var server = factory.Server;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        var (path, body) = endpoint switch
        {
            "create-product" => ("/api/products", ValidProduct),
            "get-product" => ($"/api/products/{seeded.Id}", (byte[]?)null),
            _ => throw new InvalidDataException($"Unknown endpoint for {scenarioId}.")
        };
        string[] values = credential switch
        {
            "missing" => [],
            "valid" => [ApiKey],
            "unrecognized" => [OtherKey],
            "empty" => [string.Empty],
            "whitespace" => ["   "],
            "malformed" => ["not-a-hex-token"],
            "duplicate" => [ApiKey, OtherKey],
            "comma-joined" => [Token("comma-joined")],
            _ => throw new InvalidDataException($"Unknown credential case for {scenarioId}.")
        };

        var response = await SendAsync(server, observer, path, "x-api-key", values, cancellationToken, body);
        Assert.Equal(status, response.Status);
        if (!reachesHandler)
        {
            AssertDenied(response);
        }
        else if (!createsProduct)
        {
            AssertFound(response, seeded);
        }

        Product[] created = createsProduct ? [AssertCreated(response)] : [];
        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), created, created.Length);
    }

    private sealed record AuthenticationScenario(string Id, string Endpoint, string Credential, int Status,
        bool ReachesHandler, bool CreatesProduct);
}

public sealed class ProductAuthenticationMatrixTests(ITestOutputHelper output) : ProductAuthenticationTest
{
    [Theory]
    [InlineData("none")]
    [InlineData("a")]
    [InlineData("b")]
    [InlineData("a+b")]
    public async Task Given_a_bounded_allowlist_When_running_the_selected_rows_Then_outcomes_and_storage_match(
        string allowlist)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var matrix = ReadFixture<AuthenticationMatrix>("deterministic-cases.json");
        Assert.Equal(1, matrix.SchemaVersion);
        Assert.Equal(
            ["endpoint", "target", "fieldName", "cardinality", "first", "second",
                "status", "productReads", "rowDelta", "sequenceDelta"], matrix.Fields);
        Assert.Equal(Allowlists, matrix.Groups.Select(group => group.Allowlist));
        var rows = Assert.Single(matrix.Groups, group => group.Allowlist == allowlist).Rows;
        Assert.NotEmpty(rows);

        var observer = new RequestObserver();
        await using var factory = CreateFactory(DigestsFor(allowlist), observer.Configure);
        var server = factory.Server;
        await using var connection = await OpenDatabaseAsync(cancellationToken);
        var seeded = await SeedProductAsync(connection, cancellationToken);
        var before = await ReadProductStateAsync(connection, cancellationToken);
        var created = new List<Product>();
        var sequenceDelta = 0;
        for (var index = 0; index < rows.Length; index++)
        {
            Assert.Equal(matrix.Fields.Length, rows[index].Length);
            var row = rows[index];
            var target = row[1].GetString();
            var (path, body) = (row[0].GetString(), target) switch
            {
                ("create-product", "valid") => ("/api/products", ValidProduct),
                ("create-product", "invalid") => ("/api/products", InvalidProduct),
                ("get-product", "present") => ($"/api/products/{seeded.Id}", (byte[]?)null),
                ("get-product", "missing") => ("/api/products/-1", (byte[]?)null),
                _ => throw new InvalidDataException("Unsupported endpoint/target in AUTH-01 design.")
            };
            var headerName = row[2].GetString() switch
            {
                "none" or "canonical" => "X-API-Key",
                "lowercase" => "x-api-key",
                _ => throw new InvalidDataException("Unsupported field name in AUTH-01 design.")
            };
            string[] values = row[3].GetInt32() switch
            {
                0 => [],
                1 => [Token(row[4].GetString()!)],
                2 => [Token(row[4].GetString()!), Token(row[5].GetString()!)],
                _ => throw new InvalidDataException("Unsupported cardinality in AUTH-01 design.")
            };

            var expectedStatus = row[6].GetInt32();
            var expectedCommands = row[7].GetInt32() + row[8].GetInt32();
            sequenceDelta += row[9].GetInt32();
            try
            {
                var response = await SendAsync(server, observer, path, headerName, values, cancellationToken, body);
                Assert.Equal(expectedStatus, response.Status);
                Assert.Equal(expectedCommands, response.Commands);
                switch (expectedStatus)
                {
                    case 401:
                        AssertDenied(response);
                        break;
                    case 200:
                        AssertFound(response, seeded);
                        break;
                    case 201:
                        created.Add(AssertCreated(response));
                        break;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                output.WriteLine($"AUTH-O02 allowlist {allowlist}, row {index + 1} failed.");
                throw;
            }
        }

        AssertStorage(before, await ReadProductStateAsync(connection, cancellationToken), created, sequenceDelta);
        output.WriteLine($"AUTH-O02 {allowlist} executed {rows.Length} passing rows.");
    }

    private sealed record AuthenticationMatrix(int SchemaVersion, string[] Fields, MatrixGroup[] Groups);
    private sealed record MatrixGroup(string Allowlist, JsonElement[][] Rows);
}
