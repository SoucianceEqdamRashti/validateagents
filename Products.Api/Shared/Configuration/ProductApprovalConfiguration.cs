using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Products.Api.Shared.Configuration;

internal static class ProductApprovalConfiguration
{
    private const string SettingName = "ProductApproval";

    // App Service's connection-string configuration is independent of its stack-owned app settings.
    public static IConfigurationSection GetSection(IConfiguration configuration, string localPath, string hostedKey)
    {
        var hosted = configuration.GetConnectionString(SettingName);
        if (hosted is null)
        {
            return configuration.GetSection(localPath);
        }

        try
        {
            using var document = JsonDocument.Parse(hosted);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("Eligibility", out var eligibility) || eligibility.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("Principals", out var principals) || principals.ValueKind != JsonValueKind.Array ||
                eligibility.EnumerateObject().Any(property => !IsSelector(property)) ||
                principals.EnumerateArray().Any(principal => principal.ValueKind != JsonValueKind.Object))
            {
                throw InvalidConfiguration();
            }

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(hosted));
            var settings = new ConfigurationBuilder().AddJsonStream(stream).Build();
            // JSON configuration represents an empty array with a scalar marker.
            // The shape check already distinguishes those arrays from invalid scalar input.
            var entries = settings.AsEnumerable().Where(entry => entry.Key is not
                ("Principals" or "Eligibility:ProductIds" or "Eligibility:NamePrefixes"));
            return new ConfigurationBuilder().AddInMemoryCollection(entries).Build().GetSection(hostedKey);
        }
        catch (Exception error) when (error is JsonException or FormatException)
        {
            throw InvalidConfiguration();
        }
    }

    private static bool IsSelector(JsonProperty property) =>
        property.Value.ValueKind == JsonValueKind.Array && property.Name switch
        {
            "ProductIds" => property.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Number),
            "NamePrefixes" => property.Value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String),
            _ => false
        };

    private static OptionsValidationException InvalidConfiguration() =>
        new(Options.DefaultName, typeof(ProductApprovalConfiguration), ["Invalid hosted product approval configuration."]);
}
