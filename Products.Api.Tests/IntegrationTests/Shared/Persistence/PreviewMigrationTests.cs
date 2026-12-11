using System.Net;
using Xunit;

public sealed class PreviewMigrationTests : ProductEndpointTest
{
    [Fact]
    public async Task Preview_rejects_pending_migrations_without_creating_migration_history()
    {
        await using var preview = CreateFactory(verifyMigrationsOnly: true);

        var exception = Assert.Throws<InvalidOperationException>(() => preview.CreateClient());

        Assert.Contains("pending migrations", exception.Message);
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = CreateDatabaseConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT NOT EXISTS (SELECT 1 FROM pg_tables WHERE schemaname = 'public')
            """;
        Assert.Equal(true, await command.ExecuteScalarAsync(cancellationToken));
    }

    [Fact]
    public async Task Preview_is_healthy_when_the_database_is_already_migrated()
    {
        await using (var application = CreateFactory())
        {
            using var client = application.CreateClient();
        }

        await using var preview = CreateFactory(verifyMigrationsOnly: true);
        using var previewClient = preview.CreateClient();
        using var response = await previewClient.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Preview_rejects_migration_history_left_by_a_different_draft()
    {
        await using (var application = CreateFactory())
        {
            using var client = application.CreateClient();
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = CreateDatabaseConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ('20990101000000_OtherDraft', '10.0.0')
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);

        await using var preview = CreateFactory(verifyMigrationsOnly: true);
        var exception = Assert.Throws<InvalidOperationException>(() => preview.CreateClient());
        Assert.Contains("unexpected migration history", exception.Message);
        command.CommandText = """
            SELECT COUNT(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20990101000000_OtherDraft'
            """;
        Assert.Equal(1L, await command.ExecuteScalarAsync(cancellationToken));
    }
}
