using Xunit;

namespace Products.Architecture.Tests;

public sealed class RuleDetectionTests
{
    private static readonly Lazy<ArchitectureModel> Fixtures = new(() => ArchitectureModel.ForFixtures());

    [Fact]
    [Trait("Rule", "ARCH-001")]
    public void ARCH_001_Detects_direct_publication_and_dispatcher_callbacks_in_a_new_feature()
    {
        var violations = FitnessRules.EndpointPublication(Fixtures.Value);
        Assert.Contains(violations, message =>
            message.Contains("InventoryEndpoint") && message.Contains("IInventoryPublisher"));
        Assert.Contains(violations, message =>
            message.Contains("InventoryDispatcher") && message.Contains("InventoryEndpoint"));
        Assert.Contains(violations, message =>
            message.Contains("InventoryEndpoint") && message.Contains("InventoryGateway"));
        Assert.Contains(violations, message => message.Contains("InventoryRoutes") && message.Contains("InventoryGateway"));
        Assert.Contains(violations, message => message.Contains("Drain") && message.Contains("InventoryRoutes"));
    }

    [Fact]
    [Trait("Rule", "ARCH-002")]
    public void ARCH_002_Detects_HTTP_context_and_endpoint_dependencies_in_shared_data()
    {
        var violations = FitnessRules.SharedData(Fixtures.Value);
        Assert.Contains(violations, message =>
            message.Contains("LeakyInventoryData") && message.Contains("HttpContext"));
        Assert.Contains(violations, message =>
            message.Contains("LeakyEndpointData") && message.Contains("InventoryEndpoint"));
        Assert.Contains(violations, message => message.Contains("ReceiptPublisher") && message.Contains("HttpContext"));
        Assert.Contains(violations, message => message.Contains("FauxComposer") && message.Contains("InventoryGateway"));
        Assert.DoesNotContain(violations, message => message.Contains($"({typeof(Fixtures.InventoryData).FullName}) ->"));
    }

    [Fact]
    [Trait("Rule", "ARCH-003")]
    public void ARCH_003_Detects_a_cycle_between_new_features_with_the_same_CLR_namespace()
    {
        var cycle = Assert.Single(FitnessRules.Cycles(Fixtures.Value),
            message => message.Contains("between slices") && message.Contains("Reporting/Summary"));
        Assert.Contains("Inventory/Search", cycle);
        Assert.Contains("Reporting/Summary", cycle);
        Assert.Contains("SearchCriteria", cycle);
        Assert.Contains("InventorySummary", cycle);
    }

    [Fact]
    [Trait("Rule", "ARCH-003")]
    public void ARCH_003_Detects_shared_mediated_cycles_and_cycles_formed_by_different_use_cases()
    {
        var cycles = FitnessRules.Cycles(Fixtures.Value);
        Assert.Contains(cycles, cycle => cycle.Contains("Shared/Relay") && cycle.Contains("Forecast/Calculate"));
        Assert.Contains(cycles, cycle => cycle.Contains("between features") &&
            cycle.Contains("Billing/Charge") && cycle.Contains("Ledger/Read"));
        Assert.DoesNotContain(cycles, cycle => cycle.Contains("between slices") &&
            (cycle.Contains("Billing/") || cycle.Contains("Ledger/")));
    }

    [Fact]
    public void Discovery_fails_for_a_source_component_missing_from_the_build()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => ArchitectureModel.Build([
            new("Stale fixture", typeof(RuleDetectionTests).Assembly,
                [new("Inventory.UnbuiltEndpoint", "Inventory/Search/UnbuiltEndpoint.cs", "Inventory/Search", ComponentRole.UseCase, true)])
        ], fixtureOnly: true));

        Assert.Contains("ARCH-DISCOVERY", exception.Message);
        Assert.Contains("Inventory.UnbuiltEndpoint", exception.Message);
    }
}
