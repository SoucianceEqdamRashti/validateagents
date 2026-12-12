# Products architecture tests

The xUnit v3 project uses ArchUnitNET against the compiled production assemblies. From a Git checkout, run:

```powershell
dotnet test Products.Architecture.Tests/Products.Architecture.Tests.csproj
```

The same tests run in Release in Main CI, branch preview packaging, and release packaging. The [solution test runner](../scripts/Test-Solution.ps1) discovers every `*.Tests.csproj` in the solution and keeps its TRX separate. The AUTH-01 workflow continues to use the API suite's own result. No Docker is needed by the architecture project.

## Discovery

- Include each maintained C# project in [Products.slnx](../Products.slnx). A `*.Tests.csproj` must declare itself as a test project through the SDK or `IsTestProject`. MSBuild builds and inventories all other C# projects automatically. Git's tracked and nonignored project inventory, the solution, and the built production assembly inventory must agree.
- Within a production project use `<Feature>/<UseCase>/`, `<Feature>/Shared/`, or `Shared/<Capability>/` for source declarations. `Program.cs` owns the host. A new use-case folder, feature name, or namespace needs no entry in the tests.
- Match source declarations to compiled types inside the correct assembly. Missing types, unowned source, mismatched partial declarations, missing build output, and empty key rule groups fail with `ARCH-DISCOVERY`. Compiler-generated types are outside the source inventory.
- Identify HTTP slices from endpoint types and compiled routing dependencies, which include aliases. Identify publication from `Publish/`, `*Publisher` types and implementers of `IHostedService`. Types in feature `Shared/` stay covered by ARCH-002 even if they also qualify as publication. A registration-only static route composer is allowed to compose slices.

## Rules and intentional fixtures

| Rule | Baseline test | Deliberate violation |
| --- | --- | --- |
| ARCH-001 | `ARCH_001_Synchronous_endpoint_slices_and_publication_are_independent` | `ARCH_001_Detects_direct_publication_and_dispatcher_callbacks_in_a_new_feature` exercises both directions, an aliased routing type, an inherited hosted service, and an asynchronous publication call. |
| ARCH-002 | `ARCH_002_Feature_shared_data_is_independent_of_entry_points_and_dispatch` | `ARCH_002_Detects_HTTP_context_and_endpoint_dependencies_in_shared_data` checks for HTTP context, a direct endpoint callback, and a shared record with a publisher suffix. |
| ARCH-003 | `ARCH_003_Use_case_slices_do_not_form_dependency_cycles` | `ARCH_003_Detects_a_cycle_between_new_features_with_the_same_CLR_namespace` and `ARCH_003_Detects_shared_mediated_cycles_and_cycles_formed_by_different_use_cases` exercise physical slice owners, shared components and feature-level cycles. |

Deliberately invalid C# lives under `Fixtures/` in this test assembly. Discovery tests also demonstrate that missing compiled declarations fail. There are no violation fixtures in the production assembly.

## Enforcement boundaries

The compiled dependency graph can miss constants inlined by the compiler, string-based reflection, configuration-driven binding and dependencies removed by optimization. [SRC-001](../docs/architecture-governance.md#src-001--prevent-direct-coupling-between-slice-implementations) owns source-level isolation, including the existing Add-to-Get route-name constant. Semantic authoring checks belong in Roslyn. Runtime wiring and behavior belong in the existing integration checks.

[GOV-001](../docs/architecture-governance.md#gov-001--keep-production-source-with-its-owner) owns physical placement such as the DbContext and migrations. [VER-003](../docs/architecture-governance.md#ver-003--preserve-production-engine-persistence-and-outbox-guarantees) owns real PostgreSQL integration, migrations and transaction guarantees. The current flattened CLR namespaces are preserved. Project-reference cycles are handled by MSBuild. The source-to-assembly check intentionally surfaces unsupported source layouts or generator output as discovery errors so they can be classified explicitly.
