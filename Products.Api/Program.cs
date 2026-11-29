using Azure.Core;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Products.Api.Authentication;
using Products.Api.Products;
using Products.Api.Versioning;

var builder = WebApplication.CreateBuilder(args);
var managedIdentity = builder.Configuration.GetValue<bool>("Database:UseManagedIdentity")
    ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
    : null;

builder.Services.AddSingleton(_ =>
{
    var connectionString = builder.Configuration.GetConnectionString("Products")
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
builder.Services.AddDbContext<ProductsDbContext>((services, options) =>
    options.UseNpgsql(services.GetRequiredService<NpgsqlDataSource>()));
builder.Services.AddHealthChecks().AddCheck<PostgresHealthCheck>("postgres", timeout: TimeSpan.FromSeconds(10));
if (!string.IsNullOrWhiteSpace(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddOpenTelemetry().UseAzureMonitor(options => options.Credential = managedIdentity);
}
builder.Services.AddValidation();
// Keep request binding failures as client errors in every environment.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.AddProblemDetails();
builder.Services.AddApiKeyAuthentication();
builder.Services.AddOpenApi(options => options.AddDocumentTransformer(ApiKeyAuthentication.DocumentScheme));

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapProducts();
app.MapVersion();
app.MapHealthChecks("/health").AllowAnonymous();

await using (var scope = app.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<ProductsDbContext>();
    await database.Database.MigrateAsync(app.Lifetime.ApplicationStopping);
}

await app.RunAsync();

public partial class Program;

internal sealed class PostgresHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("SELECT 1");
        command.CommandTimeout = 5;
        await command.ExecuteScalarAsync(cancellationToken);
        return HealthCheckResult.Healthy();
    }
}
