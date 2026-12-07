namespace Products.Architecture.Tests.Fixtures;

internal abstract class Drain : InventoryDispatcher
{
    internal static void CallEntryPoint() => InventoryRoutes.Map(null!);
}
