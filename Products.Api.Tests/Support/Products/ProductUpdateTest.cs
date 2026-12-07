using System.Net;
using System.Net.Http.Json;
using Npgsql;
using Xunit;

public abstract class ProductUpdateTest : ProductAuthenticationTest
{
    protected static async Task<(Product Product, string Tag)> ReadAsync(
        HttpClient client, int id, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync($"/api/products/{id}", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var tag = Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(response.Headers.ETag);
        Assert.False(tag.IsWeak);
        Assert.NotEqual("*", tag.Tag);
        return (Assert.IsType<Product>(await response.Content.ReadFromJsonAsync<Product>(cancellationToken)),
            tag.ToString());
    }

    protected static async Task<long> VersionAsync(NpgsqlConnection connection, int id, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""SELECT "Version" FROM "Products" WHERE "Id" = @id;""", connection);
        command.Parameters.AddWithValue("id", id);
        return Assert.IsType<long>(await command.ExecuteScalarAsync(cancellationToken));
    }

    protected static async Task<HttpResponseMessage> SendUpdateAsync(
        HttpClient client, int id, byte[] body, string[] tags, CancellationToken cancellationToken,
        string[]? credentials = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{id}")
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new("application/json");
        if (tags.Length > 0)
            Assert.True(request.Headers.TryAddWithoutValidation("If-Match", tags));
        if (credentials is { Length: > 0 })
            Assert.True(request.Headers.TryAddWithoutValidation("X-API-Key", credentials));
        return await client.SendAsync(request, cancellationToken);
    }
}
