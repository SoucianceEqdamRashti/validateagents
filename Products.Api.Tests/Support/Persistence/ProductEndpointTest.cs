using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

[Trait("Execution", "PostgreSql")]
public abstract class ProductEndpointTest : IAsyncLifetime
{
    private PostgreSqlTestDatabase? database;
    private PostgreSqlContainer? dedicatedContainer;

    protected string ApiKey { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    protected virtual bool RequiresDedicatedContainer => false;
    protected string DatabaseConnectionString =>
        database?.ConnectionString ?? dedicatedContainer?.GetConnectionString()
        ?? throw new InvalidOperationException("The test database has not been initialized.");

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        if (RequiresDedicatedContainer)
        {
            dedicatedContainer = await PostgreSqlAssemblyFixture.StartContainerAsync(cancellationToken);
            return;
        }

        var fixture = (await TestContext.Current.GetFixture<PostgreSqlAssemblyFixture>())
            ?? throw new InvalidOperationException("Register the PostgreSQL assembly fixture.");
        database = await fixture.CreateDatabaseAsync(cancellationToken);
    }

    public ValueTask DisposeAsync() =>
        dedicatedContainer?.DisposeAsync() ?? database?.DisposeAsync() ?? ValueTask.CompletedTask;

    protected Task StopDedicatedPostgreSqlAsync(CancellationToken cancellationToken) =>
        (dedicatedContainer ?? throw new InvalidOperationException("This test requires a dedicated PostgreSQL container."))
        .StopAsync(cancellationToken);

    protected NpgsqlConnection CreateDatabaseConnection() =>
        new(new NpgsqlConnectionStringBuilder(DatabaseConnectionString) { Pooling = false }.ConnectionString);

    protected WebApplicationFactory<Program> CreateFactory(bool configureApiKey = true, bool verifyMigrationsOnly = false) =>
        CreateFactory(configureApiKey ? [Digest(ApiKey)] : [], verifyMigrationsOnly: verifyMigrationsOnly);

    protected static string Digest(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(key)));

    protected WebApplicationFactory<Program> CreateFactory(IReadOnlyList<string> hashes,
        Action<ILoggingBuilder>? configureLogging = null, string environment = "Development",
        bool verifyMigrationsOnly = false, Action<IWebHostBuilder>? customize = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            if (Environment.GetEnvironmentVariable("PRODUCTS_TEST_ISOLATE_EF_MODEL_CACHE") == "1")
            {
                builder.ConfigureTestServices(PerHostModelCacheKeyFactory.ConfigureTestHost);
            }

            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                const string hashSection = "Authentication:ApiKey:KeyHashes";
                var inherited = configuration.Build();
                using var disposable = ReferenceEquals(inherited, configuration) ? null : inherited as IDisposable;
                var settings = inherited.GetSection(hashSection).GetChildren()
                    .ToDictionary(child => child.Path, _ => (string?)null, StringComparer.OrdinalIgnoreCase);
                for (var index = 0; index < hashes.Count; index++)
                {
                    settings[$"{hashSection}:{index}"] = hashes[index];
                }

                settings["ConnectionStrings:Products"] = DatabaseConnectionString;
                settings["Database:UseManagedIdentity"] = "false";
                settings["Database:VerifyMigrationsOnly"] = verifyMigrationsOnly ? "true" : "false";
                settings["APPLICATIONINSIGHTS_CONNECTION_STRING"] = null;
                configuration.AddInMemoryCollection(settings);
            });
            if (configureLogging is not null)
            {
                builder.ConfigureLogging(configureLogging);
            }

            customize?.Invoke(builder);
        });

    protected HttpClient CreateAuthenticatedClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", ApiKey);
        return client;
    }

    protected sealed record Product(int Id, string Name, decimal Price);
}
