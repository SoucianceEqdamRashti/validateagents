using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Products.Api.Shared.Configuration;

namespace Products.Api.Authentication;

internal static class ApiKeyAuthentication
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-API-Key";
    public const int HexLength = 64;
    public const string ApprovalActorPolicy = "ProductApprovalActor";
    public const string ApproverPolicy = "ProductApprover";
    internal const string ApproverClaim = "products:approve";

    public static void AddApiKeyAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication().AddScheme<ApiKeyOptions, ApiKeyAuthenticationHandler>(Scheme, _ => { });
        services.AddAuthorizationBuilder()
            .AddPolicy(Scheme, policy => policy.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser())
            .AddPolicy(ApprovalActorPolicy, policy => policy.AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => GetActorId(context.User) is not null))
            .AddPolicy(ApproverPolicy, policy => policy.AddAuthenticationSchemes(Scheme)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => CanApprove(context.User)));

        services.AddOptions<ApiKeyOptions>(Scheme)
            .Configure<IConfiguration>(ConfigureKeys)
            .ValidateOnStart();
    }

    public static string? GetActorId(ClaimsPrincipal principal) => ApiKeyIdentity(principal)
        ?.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    public static bool CanApprove(ClaimsPrincipal principal) => ApiKeyIdentity(principal) is { } identity
        && identity.HasClaim(claim => claim.Type == ClaimTypes.NameIdentifier)
        && identity.HasClaim(ApproverClaim, "true");

    private static ClaimsIdentity? ApiKeyIdentity(ClaimsPrincipal principal) =>
        principal.Identities.FirstOrDefault(identity => identity.AuthenticationType == Scheme);

    private static void ConfigureKeys(ApiKeyOptions options, IConfiguration configuration)
    {
        var section = configuration.GetSection("Authentication:ApiKey");
        var legacyHashes = (section.GetSection("KeyHashes").Get<string[]>() ?? []).Where(IsLowerHex).ToArray();
        options.KeyHashes = legacyHashes.Select(Convert.FromHexString).ToArray();

        var principalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assignedHashes = new HashSet<string>(legacyHashes, StringComparer.Ordinal);
        var namedKeys = new List<ApiKeyPrincipalKey>();
        var principals = ProductApprovalConfiguration.GetSection(configuration, "Authentication:ApiKey:Principals", "Principals");
        if (principals.Value is not null)
        {
            throw InvalidPrincipals("Configure approval principals as a collection.");
        }

        foreach (var principal in principals.GetChildren())
        {
            var id = principal["Id"];
            if (id is not { Length: > 0 and <= 100 } ||
                !char.IsAsciiLetterOrDigit(id[0]) ||
                !id.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@') ||
                !principalIds.Add(id))
            {
                throw InvalidPrincipals("Approval principals require unique, valid actor identifiers.");
            }

            var approvalSetting = principal["CanApprove"];
            var canApprove = false;
            if (approvalSetting is not null && !bool.TryParse(approvalSetting, out canApprove))
            {
                throw InvalidPrincipals("The approval permission must be a Boolean.");
            }

            var hashes = principal.GetSection("KeyHashes");
            var configuredHashes = hashes.GetChildren().ToArray();
            if (hashes.Value is not null || configuredHashes.Length == 0)
            {
                throw InvalidPrincipals("Each approval principal requires at least one key hash.");
            }

            var actorId = id.ToLowerInvariant();
            foreach (var hashSection in configuredHashes)
            {
                if (!IsLowerHex(hashSection.Value) || !assignedHashes.Add(hashSection.Value))
                {
                    throw InvalidPrincipals("Each approval key hash must be valid and assigned only once.");
                }

                namedKeys.Add(new ApiKeyPrincipalKey(Convert.FromHexString(hashSection.Value), actorId, canApprove));
            }
        }

        options.PrincipalKeys = namedKeys;
    }

    private static OptionsValidationException InvalidPrincipals(string detail) =>
        new(Scheme, typeof(ApiKeyOptions), [detail]);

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
    public IReadOnlyList<ApiKeyPrincipalKey> PrincipalKeys { get; set; } = [];
}

internal sealed record ApiKeyPrincipalKey(byte[] Hash, string ActorId, bool CanApprove);
