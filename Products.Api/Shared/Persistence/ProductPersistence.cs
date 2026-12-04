using Azure.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Products.Api.Products;

namespace Products.Api.Shared.Persistence;

internal static class ProductPersistence
{
    internal static void AddProductPersistence(this IServiceCollection services, IConfiguration configuration,
        TokenCredential? managedIdentity)
    {
        services.AddSingleton(_ =>
        {
            var connectionString = configuration.GetConnectionString("Products")
                ?? throw new InvalidOperationException("Configure the Products PostgreSQL connection string.");
            var dataSource = new NpgsqlDataSourceBuilder(connectionString);
            if (managedIdentity is not null)
            {
                var tokenContext = new TokenRequestContext(["https://ossrdbms-aad.database.windows.net/.default"]);
                dataSource.UsePeriodicPasswordProvider(
                    async (_, cancellationToken) => (await managedIdentity.GetTokenAsync(tokenContext, cancellationToken)).Token,
                    TimeSpan.FromMinutes(5),
                    TimeSpan.FromSeconds(10));
            }

            return dataSource.Build();
        });
        services.AddDbContext<ProductsDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddHealthChecks().AddCheck<PostgresHealthCheck>("postgres", timeout: TimeSpan.FromSeconds(10));
    }

    private sealed class PostgresHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            await using var command = dataSource.CreateCommand("SELECT 1");
            command.CommandTimeout = 5;
            await command.ExecuteScalarAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
    }
}
