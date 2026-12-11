using Npgsql;
using Respawn;
using Respawn.Graph;
using Xunit;

public sealed class PostgreSqlRespawnTests : ProductEndpointTest
{
    [Fact]
    public async Task Reset_clears_workload_rows_and_preserves_history_reference_data_and_other_databases()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var fixture = (await TestContext.Current.GetFixture<PostgreSqlAssemblyFixture>())!;
        await using var otherDatabase = await fixture.CreateDatabaseAsync(cancellationToken);

        // Start the real application once to apply the actual migrations. Stop its workers before resetting rows.
        await using (var factory = CreateFactory())
        using (var client = factory.CreateClient())
        using (var health = await client.GetAsync("/health", cancellationToken))
        {
            health.EnsureSuccessStatusCode();
        }

        await using var connection = CreateDatabaseConnection();
        await connection.OpenAsync(cancellationToken);
        await using var other = new NpgsqlConnection(otherDatabase.ConnectionString);
        await other.OpenAsync(cancellationToken);

        const string migrationHistory = """
            SELECT array_agg("MigrationId" ORDER BY "MigrationId") FROM "__EFMigrationsHistory"
            """;
        var migrations = await ReadAsync<string[]>(connection, migrationHistory, cancellationToken);
        Assert.NotEmpty(migrations);

        await ExecuteAsync(connection, """
            CREATE TABLE "PreviewProductFixture" ("ProductId" integer PRIMARY KEY REFERENCES "Products" ("Id"));
            CREATE TABLE "PreviewReference" ("Label" text PRIMARY KEY);
            INSERT INTO "PreviewReference" VALUES ('keep');

            WITH product AS (
                INSERT INTO "Products" ("Name", "Price") VALUES ('preview product', 19)
                RETURNING "Id", "Name", "Price"
            ), child AS (
                INSERT INTO "PreviewProductFixture" SELECT "Id" FROM product
            )
            INSERT INTO "ProductUpdateOutbox" ("EventId", "ProductId", "ProductVersion", "Name", "Price", "AttemptCount")
            SELECT gen_random_uuid(), "Id", 2, "Name", "Price", 0 FROM product;

            INSERT INTO "ProductDeletionOutbox" ("EventId", "ProductId", "ProductVersion", "AttemptCount")
            VALUES (gen_random_uuid(), 100001, 3, 0);
            """, cancellationToken);
        await ExecuteAsync(other, """
            CREATE TABLE "Products" ("Name" text NOT NULL);
            INSERT INTO "Products" VALUES ('other database');
            """, cancellationToken);

        const string workloadCounts = """
            SELECT ARRAY[(SELECT count(*) FROM "Products"), (SELECT count(*) FROM "PreviewProductFixture"),
                         (SELECT count(*) FROM "ProductUpdateOutbox"), (SELECT count(*) FROM "ProductDeletionOutbox")]
            """;
        var countsBeforeReset = await ReadAsync<long[]>(connection, workloadCounts, cancellationToken);
        Assert.Equal([1L, 1L, 1L, 1L], countsBeforeReset);

        var respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            SchemasToInclude = ["public"],
            TablesToInclude =
            [
                new Table("public", "Products"),
                new Table("public", "PreviewProductFixture"),
                new Table("public", "ProductUpdateOutbox"),
                new Table("public", "ProductDeletionOutbox"),
            ],
        });

        await respawner.ResetAsync(connection);
        var countsAfterReset = await ReadAsync<long[]>(connection, workloadCounts, cancellationToken);
        Assert.Equal([0L, 0L, 0L, 0L], countsAfterReset);
        await respawner.ResetAsync(connection);

        var countsAfterSecondReset = await ReadAsync<long[]>(connection, workloadCounts, cancellationToken);
        Assert.Equal(countsAfterReset, countsAfterSecondReset);
        Assert.Equal(migrations, await ReadAsync<string[]>(connection, migrationHistory, cancellationToken));
        Assert.Equal("keep", await ReadAsync<string>(connection, """SELECT "Label" FROM "PreviewReference" """, cancellationToken));
        Assert.Equal("other database", await ReadAsync<string>(other, """SELECT "Name" FROM "Products" """, cancellationToken));
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<T> ReadAsync<T>(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Assert.IsType<T>(await command.ExecuteScalarAsync(cancellationToken));
    }
}
