using Routes = Microsoft.AspNetCore.Routing.RouteGroupBuilder;

namespace Products.Architecture.Tests.Fixtures;

internal static class InventoryRoutes
{
    internal static void Map(Routes routes)
    {
        routes.ToString();
        InventoryGateway.Send();
    }
}
