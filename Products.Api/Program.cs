using System.Reflection;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Products.Api.Authentication;
using Products.Api.Products;
using Products.Api.Products.Events;
using Products.Api.Shared.Observability;
using Products.Api.Shared.Persistence;
using Products.Api.Versioning;

var builder = WebApplication.CreateBuilder(args);
var managedIdentity = builder.Configuration.GetValue<bool>("Database:UseManagedIdentity")
    ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
    : null;

builder.Services.AddProductPersistence(builder.Configuration, managedIdentity);
builder.Services.AddOptions<BulkUpdateOptions>()
    .BindConfiguration(BulkUpdateOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProductUpdateOutbox>();
builder.Services.AddHostedService<ProductUpdateDispatcher>();
if (!string.IsNullOrWhiteSpace(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddOpenTelemetry()
        .WithTracing(tracing => tracing.AddSource(ProductUpdateDispatcher.ActivitySourceName))
        .UseAzureMonitor(options => options.Credential = managedIdentity);
}
builder.Services.AddValidation();
// Keep request binding failures as client errors in every environment.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.AddProblemDetails();
builder.Services.AddApiKeyAuthentication();
builder.Services.AddOpenApi(options => options.AddDocumentTransformer(ApiKeyAuthentication.DocumentScheme));

var app = builder.Build();

app.UseMiddleware<RequestTracing>();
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
    var verifyMigrationsOnly = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(attribute => attribute is { Key: "PreviewVerifyMigrations", Value: "true" })
        || app.Configuration.GetValue<bool>("Database:VerifyMigrationsOnly");
    if (verifyMigrationsOnly)
    {
        // A previous preview may have applied migrations absent from this build.
        var appliedMigrations = await database.Database.GetAppliedMigrationsAsync(app.Lifetime.ApplicationStopping);
        var expectedMigrations = database.Database.GetMigrations();
        if (!appliedMigrations.SequenceEqual(expectedMigrations, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "The preview database has pending migrations or unexpected migration history. Complete the approved preview database preparation and retry.");
        }
    }
    else
    {
        await database.Database.MigrateAsync(app.Lifetime.ApplicationStopping);
    }
}

await app.RunAsync();

public partial class Program;
