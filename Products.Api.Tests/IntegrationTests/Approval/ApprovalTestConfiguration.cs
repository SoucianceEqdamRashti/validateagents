using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Products.Api.Tests.IntegrationTests.Approval;

internal static class ApprovalTestConfiguration
{
    public const string Submitter = "catalogue-submitter";
    public const string Approver = "catalogue-approver";

    public static string NewKey() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static HttpClient Client(WebApplicationFactory<Program> factory, string key)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", key);
        return client;
    }

    public static void AddPolicy(IConfigurationBuilder configuration, string submitterDigest, string approverDigest,
        bool enablePrefix = true, int? coveredProductId = null)
    {
        const string principals = "Authentication:ApiKey:Principals";
        var settings = new Dictionary<string, string?>
        {
            [$"{principals}:0:Id"] = Submitter,
            [$"{principals}:0:CanApprove"] = "false",
            [$"{principals}:0:KeyHashes:0"] = submitterDigest,
            [$"{principals}:1:Id"] = Approver,
            [$"{principals}:1:CanApprove"] = "true",
            [$"{principals}:1:KeyHashes:0"] = approverDigest
        };
        if (enablePrefix)
        {
            settings["Products:Approval:NamePrefixes:0"] = "Review";
        }

        if (coveredProductId is { } id)
        {
            settings["Products:Approval:ProductIds:0"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        configuration.AddInMemoryCollection(settings);
    }
}
