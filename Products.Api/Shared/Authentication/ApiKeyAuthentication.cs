using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Products.Api.Authentication;

internal static class ApiKeyAuthentication
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-API-Key";
    public const int HexLength = 64;

    public static void AddApiKeyAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication().AddScheme<ApiKeyOptions, ApiKeyAuthenticationHandler>(Scheme, _ => { });
        services.AddAuthorizationBuilder().AddPolicy(Scheme, policy =>
            policy.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());

        services.AddOptions<ApiKeyOptions>(Scheme).Configure<IConfiguration>((options, configuration) =>
        {
            var configuredHashes = configuration.GetSection("Authentication:ApiKey:KeyHashes").Get<string[]>() ?? [];
            options.KeyHashes = configuredHashes.Where(IsLowerHex).Select(Convert.FromHexString).ToArray();
        });
    }

    public static bool IsLowerHex([NotNullWhen(true)] string? value) =>
        value is { Length: HexLength } && value.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static Task DocumentScheme(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes.Add(Scheme, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = HeaderName
        });
        return Task.CompletedTask;
    }

    public static Task DocumentRequirement(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(Scheme, context.Document)] = []
        });
        return Task.CompletedTask;
    }
}

internal sealed class ApiKeyOptions : AuthenticationSchemeOptions
{
    public IReadOnlyList<byte[]> KeyHashes { get; set; } = [];
}
