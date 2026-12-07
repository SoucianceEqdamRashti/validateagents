using Microsoft.AspNetCore.Routing;

namespace Products.Architecture.Tests.Fixtures;

internal static class InventoryEndpoint
{
    internal static void Map(RouteGroupBuilder routes) => routes.ToString();

    internal static void SendDirectly(IInventoryPublisher publisher) => publisher.Send();

    internal static async Task SendFromContinuationAsync()
    {
        await Task.Yield();
        InventoryGateway.Send();
    }
}

internal sealed record SearchCriteria(InventorySummary Summary);
