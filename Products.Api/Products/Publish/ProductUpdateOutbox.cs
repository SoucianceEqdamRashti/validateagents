using Npgsql;

namespace Products.Api.Products.Events;

internal sealed class ProductUpdateOutbox(NpgsqlDataSource dataSource)
{
    public async Task<OutboxClaim?> ClaimAsync(ProductEventKind kind, TimeSpan lease, CancellationToken cancellationToken)
    {
        var claimToken = Guid.NewGuid();
        var table = Table(kind);
        var payloadColumns = kind == ProductEventKind.Deletion
            ? "entry.\"OccurredAt\", entry.\"RequestTraceParent\""
            : "entry.\"Name\", entry.\"Price\", entry.\"RequestTraceParent\"";
        await using var command = dataSource.CreateCommand($"""
            WITH candidate AS (
                SELECT "EventId"
                FROM {table}
                WHERE "PublishedAt" IS NULL AND "AvailableAt" <= statement_timestamp()
                ORDER BY "AvailableAt", "EventId"
                LIMIT 1
                FOR UPDATE SKIP LOCKED
            )
            UPDATE {table} AS entry
            SET "ClaimToken" = $1,
                "AvailableAt" = statement_timestamp() + $2,
                "AttemptCount" = entry."AttemptCount" + 1
            FROM candidate
            WHERE entry."EventId" = candidate."EventId"
            RETURNING entry."EventId", entry."ProductId", entry."ProductVersion", entry."AttemptCount",
                      {payloadColumns}
            """);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = claimToken });
        command.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = lease });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var eventId = reader.GetGuid(0);
        var productId = reader.GetInt32(1);
        var version = reader.GetInt64(2);
        var attempt = reader.GetInt64(3);
        if (kind == ProductEventKind.Deletion)
        {
            var deleted = new ProductDeletedEvent(eventId, productId, version, reader.GetFieldValue<DateTimeOffset>(4));
            var traceParent = reader.IsDBNull(5) ? null : reader.GetString(5);
            return new OutboxClaim(kind, eventId, productId, claimToken, attempt, traceParent,
                (publisher, token) => publisher.PublishAsync(deleted, token));
        }

        var updated = new ProductUpdatedEvent(eventId, productId, version, reader.GetString(4), reader.GetDecimal(5));
        var updateTraceParent = reader.IsDBNull(6) ? null : reader.GetString(6);
        return new OutboxClaim(kind, eventId, productId, claimToken, attempt, updateTraceParent,
            (publisher, token) => publisher.PublishAsync(updated, token));
    }

    public async Task<bool> MarkPublishedAsync(OutboxClaim claim, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            UPDATE {Table(claim.Kind)}
            SET "PublishedAt" = statement_timestamp(), "ClaimToken" = NULL
            WHERE "EventId" = $1 AND "ClaimToken" = $2 AND "PublishedAt" IS NULL
            """);
        BindClaim(command, claim);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> RescheduleAsync(OutboxClaim claim, TimeSpan delay, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            UPDATE {Table(claim.Kind)}
            SET "AvailableAt" = statement_timestamp() + $3, "ClaimToken" = NULL
            WHERE "EventId" = $1 AND "ClaimToken" = $2 AND "PublishedAt" IS NULL
            """);
        BindClaim(command, claim);
        command.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = delay });
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static void BindClaim(NpgsqlCommand command, OutboxClaim claim)
    {
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = claim.EventId });
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = claim.Token });
    }

    // Both identifiers are application-owned SQL, independent of stored or caller input.
    private static string Table(ProductEventKind kind) => kind == ProductEventKind.Deletion
        ? "\"ProductDeletionOutbox\""
        : "\"ProductUpdateOutbox\"";
}

internal enum ProductEventKind { Update, Deletion }

internal sealed record OutboxClaim(ProductEventKind Kind, Guid EventId, int ProductId, Guid Token, long Attempt,
    string? RequestTraceParent, Func<IProductEventPublisher, CancellationToken, Task> PublishAsync);
