using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

[assembly: AssemblyFixture(typeof(PostgreSqlAssemblyFixture))]

public sealed class PostgreSqlAssemblyFixture : IAsyncDisposable
{
    private readonly Lazy<Task> startup;
    private PostgreSqlContainer? container;
    private NpgsqlDataSource? maintenance;

    public PostgreSqlAssemblyFixture() => startup = new Lazy<Task>(StartAsync);

    internal static async Task<PostgreSqlContainer> StartContainerAsync(CancellationToken cancellationToken)
    {
        var instance = new PostgreSqlBuilder("postgres:17-alpine").Build();
        try
        {
            await instance.StartAsync(cancellationToken);
            return instance;
        }
        catch (Exception startupFailure)
        {
            try
            {
                await instance.DisposeAsync();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(startupFailure, cleanupFailure);
            }

            throw;
        }
    }

    internal async Task<PostgreSqlTestDatabase> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        await startup.Value.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var name = $"products_test_{Guid.NewGuid():N}";
        var server = maintenance!;
        // Npgsql may redact the maintenance data source password after it is first opened.
        var settings = new NpgsqlConnectionStringBuilder(container!.GetConnectionString()) { Database = name };
        var database = new PostgreSqlTestDatabase(server, name, settings.ConnectionString);
        // Once issued, CREATE has an administrative deadline independent of case cancellation.
        await using var command = server.CreateCommand($"CREATE DATABASE \"{name}\" TEMPLATE template0");
        command.CommandTimeout = 30;
        try
        {
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch (Exception creationFailure)
        {
            try
            {
                await database.DisposeAsync();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(creationFailure, cleanupFailure);
            }

            throw;
        }

        return database;
    }

    public async ValueTask DisposeAsync()
    {
        if (!startup.IsValueCreated)
        {
            return;
        }

        try
        {
            await startup.Value;
        }
        finally
        {
            try
            {
                if (maintenance is not null)
                {
                    await maintenance.DisposeAsync();
                }
            }
            finally
            {
                if (container is not null)
                {
                    await container.DisposeAsync();
                }
            }
        }
    }

    private async Task StartAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        container = await StartContainerAsync(timeout.Token);
        var settings = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = "postgres" };
        maintenance = NpgsqlDataSource.Create(settings.ConnectionString);
    }
}

internal sealed class PostgreSqlTestDatabase(NpgsqlDataSource maintenance, string name, string connectionString) : IAsyncDisposable
{
    public string ConnectionString => connectionString;

    public async ValueTask DisposeAsync()
    {
        // The case may already be canceled. Limit cleanup to this fixture-generated database name.
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var command = maintenance.CreateCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        await command.ExecuteNonQueryAsync(cleanup.Token);
    }
}
