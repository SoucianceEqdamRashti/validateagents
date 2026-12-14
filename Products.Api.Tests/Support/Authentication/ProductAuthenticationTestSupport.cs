using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Npgsql;
using Xunit;

public abstract class ProductAuthenticationTest : ProductEndpointTest
{
    protected static readonly string[] Allowlists = ["none", "a", "b", "a+b"];
    protected static readonly byte[] ValidProduct = JsonSerializer.SerializeToUtf8Bytes(new
    {
        name = "  Reading Lamp  ",
        price = 19.95m
    });
    protected static readonly byte[] InvalidProduct = """{"name":" ","price":19.95}"""u8.ToArray();

    protected string KeyB { get; }
    protected string OtherKey { get; }

    protected ProductAuthenticationTest()
    {
        do
        {
            KeyB = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        }
        while (KeyB == ApiKey || !Digest(KeyB).Any(character => character is >= 'a' and <= 'f'));

        do
        {
            OtherKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        }
        while (OtherKey == ApiKey || OtherKey == KeyB);
    }

    protected string[] DigestsFor(string allowlist) => allowlist switch
    {
        "none" => [],
        "a" => [Digest(ApiKey)],
        "b" => [Digest(KeyB)],
        "a+b" => [Digest(ApiKey), Digest(KeyB)],
        _ => throw new InvalidDataException("Unknown authentication allowlist.")
    };

    protected string Token(string label) => label switch
    {
        "hex64-a" => ApiKey,
        "hex64-b" => KeyB,
        "hex64-other" => OtherKey,
        "empty" => string.Empty,
        "space-only" => "   ",
        "non-hex64" => "g" + ApiKey[1..],
        "comma-joined" => $"{ApiKey},{OtherKey}",
        "hex1" => ApiKey[..1],
        "hex63" => ApiKey[..63],
        "hex65" => $"{ApiKey}a",
        "uppercase64" => "A" + ApiKey[1..],
        "non-ascii64" => "ä" + ApiKey[1..],
        "tab-only" => "\t",
        "leading-space" => $" {ApiKey}",
        "trailing-space" => $"{ApiKey} ",
        "embedded-space64" => $"{ApiKey[..32]} {ApiKey[33..]}",
        "tab-padded" => $"\t{ApiKey}",
        "semicolon-joined" => $"{ApiKey};{OtherKey}",
        _ => throw new InvalidDataException("Unknown authentication representative.")
    };

    protected static T ReadFixture<T>(string fileName) =>
        JsonSerializer.Deserialize<T>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName)),
            JsonSerializerOptions.Web) ?? throw new InvalidDataException($"Missing data in {fileName}.");

    protected async Task<NpgsqlConnection> OpenDatabaseAsync(CancellationToken cancellationToken)
    {
        var connection = CreateDatabaseConnection();
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    protected static async Task<Product> SeedProductAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO "Products" ("Name", "Price") VALUES ('Seeded Lamp', 12.50) RETURNING "Id"
            """, connection);
        var id = Assert.IsType<int>(await command.ExecuteScalarAsync(cancellationToken));
        return new Product(id, "Seeded Lamp", 12.50m);
    }

    protected static async Task<ProductState> ReadProductStateAsync(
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
        return new ProductState(products, reader.GetInt64(0), reader.GetBoolean(1));
    }

    protected static void AssertStorage(
        ProductState before, ProductState after, IReadOnlyList<Product> created, int sequenceDelta)
    {
        Assert.Equal(before.Products.Concat(created), after.Products);
        Assert.Equal(before.Sequence + sequenceDelta, after.Sequence);
        Assert.Equal(before.SequenceCalled || sequenceDelta > 0, after.SequenceCalled);
    }

    protected static async Task<ObservedResponse> SendAsync(TestServer server, RequestObserver observer, string path,
        string headerName, string[] values, CancellationToken cancellationToken, byte[]? json = null,
        string? apiKey = null)
    {
        observer.StartRequest();
        using var body = json is null ? null : new MemoryStream(json, writable: false);
        var responseContext = await server.SendAsync(context =>
        {
            var request = context.Request;
            request.Method = json is null ? HttpMethods.Get : HttpMethods.Post;
            request.Path = path;
            request.Protocol = "HTTP/1.1";
            if (values.Length > 0)
            {
                request.Headers[headerName] = new StringValues(values);
            }
            if (apiKey is not null)
            {
                request.Headers["X-API-Key"] = apiKey;
            }

            if (body is not null)
            {
                request.ContentType = "application/json";
                request.ContentLength = body.Length;
                request.Body = body;
                context.Features.Set<IHttpRequestBodyDetectionFeature>(new JsonBodyFeature());
            }
        }, cancellationToken);
        var response = responseContext.Response;
        using var responseBody = response.Body;
        using var buffer = new MemoryStream();
        await responseBody.CopyToAsync(buffer, cancellationToken);
        return new(response.StatusCode, response.Headers, buffer.ToArray(), observer.Commands);
    }

    protected static void AssertDenied(ObservedResponse response)
    {
        Assert.Equal(StatusCodes.Status401Unauthorized, response.Status);
        Assert.True(response.Challenges is ["ApiKey"], "Expected exactly one bare ApiKey challenge.");
        Assert.False(response.HasContentType, "An authentication challenge must omit Content-Type.");
        Assert.True(response.Body.Length == 0, "Expected an empty authentication challenge body.");
        Assert.Equal(0, response.Commands);
    }

    protected static void AssertFound(ObservedResponse response, Product seeded)
    {
        Assert.Equal(StatusCodes.Status200OK, response.Status);
        Assert.Equal(1, response.Commands);
        Assert.Equal(seeded, DeserializeProduct(response));
    }

    protected static Product AssertCreated(ObservedResponse response)
    {
        Assert.Equal(StatusCodes.Status201Created, response.Status);
        Assert.Equal(1, response.Commands);
        var created = DeserializeProduct(response);
        Assert.Equal("Reading Lamp", created.Name);
        Assert.Equal(19.95m, created.Price);
        var location = Assert.Single(response.Locations);
        Assert.EndsWith($"/api/products/{created.Id}", location, StringComparison.Ordinal);
        return created;
    }

    private static Product DeserializeProduct(ObservedResponse response) =>
        Assert.IsType<Product>(JsonSerializer.Deserialize<Product>(response.Body, JsonSerializerOptions.Web));

    private sealed class JsonBodyFeature : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    protected sealed record ProductState(List<Product> Products, long Sequence, bool SequenceCalled);

    protected sealed record ObservedResponse(int Status, IHeaderDictionary Headers, byte[] Body, int Commands)
    {
        public StringValues Challenges => Headers.WWWAuthenticate;
        public bool HasContentType => Headers.ContainsKey("Content-Type");
        public StringValues Locations => Headers.Location;
    }

    protected sealed class RequestObserver(bool captureMessages = false) : ILoggerProvider, ISupportExternalScope
    {
        private readonly bool captureMessages = captureMessages;
        private readonly ConcurrentQueue<string> messages = new();
        private IExternalScopeProvider scope = new LoggerExternalScopeProvider();
        private int commands;

        public IEnumerable<string> Messages => messages;
        public int Commands => Volatile.Read(ref commands);

        public void Configure(ILoggingBuilder logging) =>
            logging.ClearProviders().AddFilter<RequestObserver>(null, LogLevel.Trace).AddProvider(this);

        public void StartRequest() => Interlocked.Exchange(ref commands, 0);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => scope = scopeProvider;
        public ILogger CreateLogger(string categoryName) => new RequestLogger(this, categoryName);
        public void Dispose() { }

        private sealed class RequestLogger(RequestObserver observer, string category) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => observer.scope.Push(state);
            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (eventId == RelationalEventId.CommandExecuting && category == DbLoggerCategory.Database.Command.Name)
                {
                    Interlocked.Increment(ref observer.commands);
                }

                if (observer.captureMessages)
                {
                    observer.messages.Enqueue(formatter(state, exception));
                    Capture(state);
                    Capture(exception);
                    observer.scope.ForEachScope((value, logger) => logger.Capture(value), this);
                }
            }

            private void Capture(object? value)
            {
                if (value is IEnumerable<KeyValuePair<string, object?>> fields)
                {
                    foreach (var field in fields)
                    {
                        observer.messages.Enqueue($"{field.Key}={field.Value}");
                    }
                }
                else if (value is not null)
                {
                    observer.messages.Enqueue(value.ToString()!);
                }
            }
        }
    }
}
