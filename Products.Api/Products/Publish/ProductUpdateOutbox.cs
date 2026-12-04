using Npgsql;

namespace Products.Api.Products.Events;

internal sealed class ProductUpdateOutbox(NpgsqlDataSource dataSource)
{
    public async Task<OutboxClaim?> ClaimAsync(TimeSpan lease, CancellationToken cancellationToken)
    {
        var claimToken = Guid.NewGuid();
        await using var command = dataSource.CreateCommand(
            """
            WITH candidate AS (
                SELECT "EventId"
                FROM "ProductUpdateOutbox"
                WHERE "PublishedAt" IS NULL AND "AvailableAt" <= statement_timestamp()
                ORDER BY "AvailableAt", "EventId"
                LIMIT 1
                FOR UPDATE SKIP LOCKED
            )
            UPDATE "ProductUpdateOutbox" AS entry
            SET "ClaimToken" = $1,
                "AvailableAt" = statement_timestamp() + $2,
                "AttemptCount" = entry."AttemptCount" + 1
            FROM candidate
            WHERE entry."EventId" = candidate."EventId"
            RETURNING entry."EventId", entry."ProductId", entry."ProductVersion",
                      entry."Name", entry."Price", entry."AttemptCount"
            """);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = claimToken });
        command.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = lease });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var productUpdated = new ProductUpdatedEvent(
            reader.GetGuid(0), reader.GetInt32(1), reader.GetInt64(2), reader.GetString(3), reader.GetDecimal(4));
        return new OutboxClaim(productUpdated, claimToken, reader.GetInt64(5));
    }

    public async Task<bool> MarkPublishedAsync(OutboxClaim claim, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            UPDATE "ProductUpdateOutbox"
            SET "PublishedAt" = statement_timestamp(), "ClaimToken" = NULL
            WHERE "EventId" = $1 AND "ClaimToken" = $2 AND "PublishedAt" IS NULL
            """);
        BindClaim(command, claim);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> RescheduleAsync(OutboxClaim claim, TimeSpan delay, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            UPDATE "ProductUpdateOutbox"
            SET "AvailableAt" = statement_timestamp() + $3, "ClaimToken" = NULL
            WHERE "EventId" = $1 AND "ClaimToken" = $2 AND "PublishedAt" IS NULL
            """);
        BindClaim(command, claim);
        command.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = delay });
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static void BindClaim(NpgsqlCommand command, OutboxClaim claim)
    {
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = claim.Event.EventId });
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = claim.Token });
    }
}

internal sealed record OutboxClaim(ProductUpdatedEvent Event, Guid Token, long Attempt);
