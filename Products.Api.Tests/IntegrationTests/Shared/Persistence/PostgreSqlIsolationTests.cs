using System.Net;
using Npgsql;
using Xunit;

[Trait("Execution", "PostgreSql")]
public sealed class PostgreSqlIsolationTests
{
    [Fact]
    public async Task Concurrent_cases_share_a_server_and_isolate_contents_sequences_transactions_and_migrations()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var left = new Case();
        await using var right = new Case();
        string leftName;

        await using (left)
        {
            await Task.WhenAll(left.InitializeAsync().AsTask(), right.InitializeAsync().AsTask());
            var leftSettings = new NpgsqlConnectionStringBuilder(left.ConnectionString);
            var rightSettings = new NpgsqlConnectionStringBuilder(right.ConnectionString);
            Assert.Equal((leftSettings.Host, leftSettings.Port), (rightSettings.Host, rightSettings.Port));
            Assert.NotEqual(leftSettings.Database, rightSettings.Database);
            leftName = leftSettings.Database!;

            await using var leftConnection = left.OpenConnection();
            await using var rightConnection = right.OpenConnection();
            await Task.WhenAll(leftConnection.OpenAsync(cancellationToken), rightConnection.OpenAsync(cancellationToken));
            const string empty = """SELECT to_regclass('public."Products"') IS NULL """;
            Assert.True(await ScalarAsync<bool>(leftConnection, empty, cancellationToken));
            Assert.True(await ScalarAsync<bool>(rightConnection, empty, cancellationToken));

            await using var leftHost = left.OpenHost();
            await using var rightHost = right.OpenHost();
            using var leftClient = leftHost.CreateClient();
            using var rightClient = rightHost.CreateClient();

            const string historyCount = """SELECT count(*) FROM "__EFMigrationsHistory" """;
            var migrations = await ScalarAsync<long>(rightConnection, historyCount, cancellationToken);
            Assert.True(migrations > 0);
            Assert.Equal(migrations, await ScalarAsync<long>(leftConnection, historyCount, cancellationToken));

            await using (var transaction = await leftConnection.BeginTransactionAsync(cancellationToken))
            {
                Assert.Equal(1, await ScalarAsync<int>(leftConnection,
                    """INSERT INTO "Products" ("Name", "Price") VALUES ('Left', 1) RETURNING "Id" """, cancellationToken));
                await using var clearHistory = new NpgsqlCommand("""DELETE FROM "__EFMigrationsHistory" """, leftConnection);
                Assert.Equal(migrations, await clearHistory.ExecuteNonQueryAsync(cancellationToken));
                Assert.Equal(0L, await ScalarAsync<long>(rightConnection, """SELECT count(*) FROM "Products" """, cancellationToken));
                Assert.False(await ScalarAsync<bool>(rightConnection,
                    """SELECT is_called FROM "Products_Id_seq" """, cancellationToken));
                Assert.Equal(migrations, await ScalarAsync<long>(rightConnection, historyCount, cancellationToken));
                Assert.Equal(1, await ScalarAsync<int>(rightConnection,
                    """INSERT INTO "Products" ("Name", "Price") VALUES ('Right', 1) RETURNING "Id" """, cancellationToken));
                await transaction.RollbackAsync(cancellationToken);
            }

            Assert.Equal(0L, await ScalarAsync<long>(leftConnection, """SELECT count(*) FROM "Products" """, cancellationToken));
            Assert.Equal(migrations, await ScalarAsync<long>(leftConnection, historyCount, cancellationToken));
            Assert.Equal("Right", await ScalarAsync<string>(rightConnection, """SELECT "Name" FROM "Products" """, cancellationToken));
        }

        await using var restartedHost = right.OpenHost();
        using var restartedClient = restartedHost.CreateClient();
        using var health = await restartedClient.GetAsync("/health", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        await using var survivingConnection = right.OpenConnection();
        await survivingConnection.OpenAsync(cancellationToken);
        await using var catalog = new NpgsqlCommand("SELECT exists (SELECT FROM pg_database WHERE datname = $1)", survivingConnection);
        catalog.Parameters.Add(new NpgsqlParameter<string> { TypedValue = leftName });
        Assert.False(Assert.IsType<bool>(await catalog.ExecuteScalarAsync(cancellationToken)));
        Assert.Equal("Right", await ScalarAsync<string>(survivingConnection, """SELECT "Name" FROM "Products" """, cancellationToken));
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Assert.IsType<T>(await command.ExecuteScalarAsync(cancellationToken));
    }

    private sealed class Case : ProductEndpointTest
    {
        public string ConnectionString => DatabaseConnectionString;
        public NpgsqlConnection OpenConnection() => CreateDatabaseConnection();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> OpenHost() => CreateFactory();
    }
}
