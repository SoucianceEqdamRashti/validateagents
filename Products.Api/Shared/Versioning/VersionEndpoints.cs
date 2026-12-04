using System.Reflection;
using System.Text.Json.Serialization;

namespace Products.Api.Versioning;

internal static class VersionEndpoints
{
    public static void MapVersion(this WebApplication app)
    {
        var commitSha = typeof(VersionEndpoints).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "ReleaseCommitSha")?.Value ?? "unknown";
        var response = new VersionResponse(commitSha);

        app.MapGet("/version", () => TypedResults.Ok(response))
            .WithName("GetVersion")
            .WithSummary("Get the API build commit");
    }
}

/// <summary>The full commit SHA of the packaged API, or unknown for a local build.</summary>
internal sealed record VersionResponse([property: JsonPropertyName("commitSha")] string CommitSha);
