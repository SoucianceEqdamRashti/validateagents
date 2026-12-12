using Products.Api.Authentication;

namespace Products.Api.Products;

internal static class ProductEndpoints
{
    public static void MapProducts(this WebApplication app)
    {
        var products = app.MapGroup("/api/products")
            .WithTags("Products")
            .RequireAuthorization(ApiKeyAuthentication.Scheme)
            .AddOpenApiOperationTransformer(ApiKeyAuthentication.DocumentRequirement);

        products.MapAddProduct();
        products.MapGetProduct();
        products.MapUpdateProduct();
        products.MapBulkUpdateProducts();
        products.MapDeleteProduct();
        products.MapProductApprovals();
    }
}
