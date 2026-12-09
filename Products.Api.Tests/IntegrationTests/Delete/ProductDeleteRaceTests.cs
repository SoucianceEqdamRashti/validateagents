using System.Net;
using Npgsql;
using Xunit;
using static ProductOutboxRows;

public sealed partial class ProductDeleteTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Trait("Obligation", "PROD-05-RACE")]
    public async Task Given_two_writers_at_one_version_When_PostgreSql_unblocks_Then_only_the_first_writer_commits(
        bool deleteWins, bool bothDelete)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var cancellationToken = deadline.Token;
        await using var factory = CreateFactory();
        using var first = CreateAuthenticatedClient(factory);
        using var second = CreateAuthenticatedClient(factory);
        await using var inspector = await OpenDatabaseAsync(cancellationToken);
        var product = await SeedProductAsync(inspector, cancellationToken);
        var original = await ReadAsync(first, product.Id, cancellationToken);
        var version = await VersionAsync(inspector, product.Id, cancellationToken);

        const int gate = 5123072;
        await ExecuteAsync(inspector,
            $$"""
            CREATE FUNCTION pause_first_test_write() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock({{gate}});
                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER pause_first_test_write BEFORE {{(deleteWins ? "DELETE" : "UPDATE")}} ON "Products"
                FOR EACH ROW EXECUTE FUNCTION pause_first_test_write();
            """, cancellationToken);

        await using var locker = await OpenDatabaseAsync(cancellationToken);
        await using var reservation = await locker.BeginTransactionAsync(cancellationToken);
        await ExecuteAsync(locker, $"SELECT pg_advisory_xact_lock({gate})", cancellationToken);
        var writes = new List<Task<HttpStatusCode>>(2);
        try
        {
            writes.Add(WriteStatusAsync(first, product.Id, original.Tag, deleteWins, cancellationToken));
            await WaitForBlockedWritesAsync(inspector, 1, cancellationToken);
            writes.Add(WriteStatusAsync(second, product.Id, original.Tag, bothDelete || !deleteWins, cancellationToken));
            await WaitForBlockedWritesAsync(inspector, 2, cancellationToken);
            Assert.Equal(original, await ReadAsync(first, product.Id, cancellationToken));
            Assert.Empty(await ReadDeletionEventsAsync(inspector, cancellationToken));
            Assert.Empty(await ReadOutboxAsync(inspector, cancellationToken));

            await reservation.RollbackAsync(cancellationToken);
            var responses = await Task.WhenAll(writes);

            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.PreconditionFailed], responses);
            var deletions = await ReadDeletionEventsAsync(inspector, cancellationToken);
            var updates = await ReadOutboxAsync(inspector, cancellationToken);
            if (deleteWins)
            {
                using var lookup = await second.GetAsync($"/api/products/{product.Id}", cancellationToken);
                Assert.Equal(HttpStatusCode.NotFound, lookup.StatusCode);
                var deletion = Assert.Single(deletions);
                Assert.Equal((product.Id, version), (deletion.ProductId, deletion.Version));
                Assert.Empty(updates);
            }
            else
            {
                Assert.Equal(version + 1, await VersionAsync(inspector, product.Id, cancellationToken));
                var update = Assert.Single(updates);
                Assert.Equal((product.Id, version + 1), (update.ProductId, update.ProductVersion));
                Assert.Empty(deletions);
            }
            scheduleOutput.WriteLine($"Observed both writes blocked after version matching. " +
                                     $"Winner delete={deleteWins}, both deletes={bothDelete}; loser returned 412.");
        }
        finally
        {
            await deadline.CancelAsync();
            await reservation.DisposeAsync();
            try
            {
                await Task.WhenAll(writes);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                // Release locks and finish outstanding requests if an assertion fails.
            }
        }
    }

    private static async Task<HttpStatusCode> WriteStatusAsync(HttpClient client, int id, string tag, bool delete,
        CancellationToken cancellationToken)
    {
        using var response = delete
            ? await SendDeleteAsync(client, id, [tag], cancellationToken)
            : await SendUpdateAsync(client, id, ValidProduct, [tag], cancellationToken);
        return response.StatusCode;
    }

    private static async Task WaitForBlockedWritesAsync(NpgsqlConnection connection, int count,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE datname = current_database() AND wait_event_type = 'Lock'
                AND (position('UPDATE "Products"' in query) > 0 OR position('DELETE FROM "Products"' in query) > 0)
            """, connection);
        while (Assert.IsType<long>(await command.ExecuteScalarAsync(cancellationToken)) < count)
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
    }
}
