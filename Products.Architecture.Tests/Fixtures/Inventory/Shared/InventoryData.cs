using Microsoft.AspNetCore.Http;

namespace Products.Architecture.Tests.Fixtures;

internal sealed record LeakyInventoryData(HttpContext Context);

internal sealed record LeakyEndpointData(Action<IInventoryPublisher> Callback)
{
    internal static LeakyEndpointData FromEndpoint() => new(InventoryEndpoint.SendDirectly);
}

internal sealed record InventoryData(int Id);

internal sealed record ReceiptPublisher(HttpContext Context);
