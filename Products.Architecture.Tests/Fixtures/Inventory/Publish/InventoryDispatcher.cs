using Microsoft.Extensions.Hosting;

namespace Products.Architecture.Tests.Fixtures;

internal interface IInventoryPublisher
{
    void Send();
}

internal abstract class InventoryDispatcher : BackgroundService
{
    internal static Action<IInventoryPublisher> EndpointCallback() => InventoryEndpoint.SendDirectly;
}

internal static class InventoryGateway
{
    internal static void Send() { }
}
