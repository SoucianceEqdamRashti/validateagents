using Npgsql;

internal static class ProductOutboxRows
{
    public static async Task<IReadOnlyList<OutboxRow>> ReadOutboxAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT "EventId", "ProductId", "ProductVersion", "Name", "Price", "OccurredAt",
                   "AvailableAt", "ClaimToken", "AttemptCount", "PublishedAt"
            FROM "ProductUpdateOutbox"
            ORDER BY "ProductId", "ProductVersion"
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<OutboxRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new OutboxRow(reader.GetGuid(0), reader.GetInt32(1), reader.GetInt64(2),
                reader.GetString(3), reader.GetDecimal(4), reader.GetDateTime(5), reader.GetDateTime(6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7), reader.GetInt64(8),
                reader.IsDBNull(9) ? null : reader.GetDateTime(9)));
        }

        return rows;
    }

    public sealed record OutboxRow(Guid EventId, int ProductId, long ProductVersion, string Name, decimal Price,
        DateTime OccurredAt, DateTime AvailableAt, Guid? ClaimToken, long AttemptCount, DateTime? PublishedAt);
}
