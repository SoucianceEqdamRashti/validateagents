using Xunit;

namespace Products.Architecture.Tests;

public sealed class RepositoryArchitectureTests
{
    private static readonly Lazy<ArchitectureModel> Repository = new(ArchitectureModel.ForRepository);

    [Fact]
    [Trait("Rule", "ARCH-001")]
    public void ARCH_001_Synchronous_endpoint_slices_and_publication_are_independent() =>
        Verify(FitnessRules.EndpointPublication(Repository.Value));

    [Fact]
    [Trait("Rule", "ARCH-002")]
    public void ARCH_002_Feature_shared_data_is_independent_of_entry_points_and_dispatch() =>
        Verify(FitnessRules.SharedData(Repository.Value));

    [Fact]
    [Trait("Rule", "ARCH-003")]
    public void ARCH_003_Use_case_slices_do_not_form_dependency_cycles() =>
        Verify(FitnessRules.Cycles(Repository.Value));

    private static void Verify(string[] violations) =>
        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
}
