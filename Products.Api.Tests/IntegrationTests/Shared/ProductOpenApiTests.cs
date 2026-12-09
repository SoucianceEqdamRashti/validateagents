using System.Net;
using System.Text.Json;
using Xunit;

public sealed class ProductOpenApiTests : ProductEndpointTest
{
    [Fact]
    public async Task OpenApi_documents_API_key_requirement_for_both_product_operations()
    {
        await using var factory = CreateFactory(configureApiKey: false);
        using var client = factory.CreateClient();
        var cancellationToken = TestContext.Current.CancellationToken;
        using var response = await client.GetAsync("/openapi/v1.json", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var components = root.GetProperty("components");
        var scheme = components.GetProperty("securitySchemes").GetProperty("ApiKey");
        Assert.Equal("apiKey", scheme.GetProperty("type").GetString());
        Assert.Equal("header", scheme.GetProperty("in").GetString());
        Assert.Equal("X-API-Key", scheme.GetProperty("name").GetString());

        var paths = root.GetProperty("paths");
        var create = paths.GetProperty("/api/products").GetProperty("post");
        var lookup = paths.GetProperty("/api/products/{id}").GetProperty("get");
        var delete = paths.GetProperty("/api/products/{id}").GetProperty("delete");
        Assert.Equal("CreateProduct", create.GetProperty("operationId").GetString());
        Assert.Equal("GetProductById", lookup.GetProperty("operationId").GetString());
        Assert.Equal("DeleteProduct", delete.GetProperty("operationId").GetString());
        Assert.True(create.GetProperty("security")[0].TryGetProperty("ApiKey", out _));
        Assert.True(lookup.GetProperty("security")[0].TryGetProperty("ApiKey", out _));
        Assert.True(delete.GetProperty("security")[0].TryGetProperty("ApiKey", out _));
        Assert.False(root.TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/version").GetProperty("get").TryGetProperty("security", out _));

        var deleteParameters = delete.GetProperty("parameters").EnumerateArray().ToArray();
        Assert.Contains(deleteParameters, parameter => parameter.GetProperty("name").GetString() == "id" &&
            parameter.GetProperty("in").GetString() == "path");
        var ifMatch = Assert.Single(deleteParameters, parameter => parameter.GetProperty("name").GetString() == "If-Match");
        Assert.Equal("header", ifMatch.GetProperty("in").GetString());
        Assert.True(ifMatch.GetProperty("required").GetBoolean());
        Assert.Equal("string", ifMatch.GetProperty("schema").GetProperty("type").GetString());
        Assert.Contains("strong tag", ifMatch.GetProperty("description").GetString());
        Assert.Contains("ETag", delete.GetProperty("summary").GetString());
        Assert.False(delete.TryGetProperty("requestBody", out _));
        foreach (var statusCode in new[] { "204", "400", "401", "404", "412", "428" })
            Assert.True(delete.GetProperty("responses").TryGetProperty(statusCode, out _), $"Delete should document {statusCode}.");

        Assert.True(components.TryGetProperty("schemas", out var schemas), "Expected OpenAPI component schemas.");
        AssertSchemaReference(create.GetProperty("requestBody"), "CreateProductRequest");
        AssertSchemaReference(create.GetProperty("responses").GetProperty("201"), "ProductResponse");
        AssertSchemaReference(lookup.GetProperty("responses").GetProperty("200"), "ProductResponse");

        void AssertSchemaReference(JsonElement message, string schemaName)
        {
            var reference = message.GetProperty("content").GetProperty("application/json")
                .GetProperty("schema").GetProperty("$ref").GetString();
            Assert.Equal($"#/components/schemas/{schemaName}", reference);
            Assert.True(schemas.TryGetProperty(schemaName, out _), $"Expected the {schemaName} reference to resolve.");
        }
    }
}
