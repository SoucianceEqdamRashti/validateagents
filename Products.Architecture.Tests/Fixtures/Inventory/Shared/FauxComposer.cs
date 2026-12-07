namespace Products.Architecture.Tests.Fixtures.FalseComposition;

internal sealed class RouteGroupBuilder;

internal static class FauxComposer
{
    internal static void Map(RouteGroupBuilder routes) => InventoryGateway.Send();
}
