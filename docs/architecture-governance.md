# Architecture and governance rule catalogue

Baseline reviewed at `81ed329` on `main`. This is a proposal for human approval. Severity describes the proposed enforcement outcome. An **Error** blocks adoption of a change once enabled. A **Warning** produces a review finding. **Confirmed** means the decision is documented or explicitly established in the refactor. **Inferred** means the implementation supports the recommendation and the team still needs to approve it. A **gap** identifies a current exception, violation, or missing enforcement. Each rule has one primary enforcement mechanism.

## Baseline map

| Area | Observed structure and behavior |
| --- | --- |
| Host and projects | `Products.slnx` contains one .NET 10 API and one xUnit v3 test project. The sole project reference is tests → API. `Program.cs` composes authentication, tracing, PostgreSQL, the product routes, the dispatch worker, and startup migrations. LikeC4 describes the runtime and project dependencies. [Solution](../Products.slnx) · [API composition](../Products.Api/Program.cs) · [LikeC4 model](architecture/products.c4) |
| Add and Get | Add validates its request, inserts through `ProductsDbContext`, and returns a Location for the Get route. Get projects to `ProductResponse` and emits the ETag. Shared product state, response and ETag formatting have concrete consumers. [Add](../Products.Api/Products/Add/AddProductEndpoint.cs) · [Get](../Products.Api/Products/Get/GetProductEndpoint.cs) |
| Update and Publish | Update validates the strong precondition, checks the expected row version in the write, and commits the product and durable event row together. Publish claims due rows, calls the publisher outside the claim transaction and fences settlement by the claim token. PostgreSQL owns the durable clock. The host currently has no concrete publisher. [Update](../Products.Api/Products/Update/UpdateProductEndpoint.cs) · [Outbox store](../Products.Api/Products/Publish/ProductUpdateOutbox.cs) · [Dispatcher](../Products.Api/Products/Publish/ProductUpdateDispatcher.cs) |
| Verification | Tests are grouped by kind with shared support. Five feature specifications cover AUTH-01 and PROD-01 through PROD-04. AUTH-01 uses native TLA+, PROD-03 uses Quint and native supplements, and PROD-04 uses literate TLA+. PROD-01 and PROD-02 use implementation verification. Main CI checks AUTH-01 automatically. The documented model and mutation commands for PROD-03 and PROD-04 are local qualification paths. [Test project](../Products.Api.Tests/Products.Api.Tests.csproj) · [Feature index](../README.md#feature-verification-index) · [Local verification](../engineering/verification/README.md) |
| Delivery and tooling | Six workflows cover Main CI, architecture and schema, Bicep docs, branch preview, live release, and OIDC bootstrap. The Azure Stack skill and scripts are tracked. Some local qualification and visualization tools come from the separate skills repository or an installed skill. No ADR or glossary was found in the tracked tree. [Repository instructions](../AGENTS.md) · [Stack skill](../azure-stack-tool/SKILL.md) · [Release runbook](../infra/README.md#release-sequence) |

Three boundaries matter when choosing a tool. Add, Get, Update, product Shared and the DbContext largely share the `Products.Api.Products` CLR namespace. Publish and the shared outbox row both use `Products.Api.Products.Events`. Test classes currently use the global namespace. Use source ownership for slice boundaries and compiled types for targeted dependencies. Folder equality, one class per file, a fixed number of slices, and a model per feature are outside the proposed rules. [ArchUnitNET guide](https://archunitnet.readthedocs.io/en/latest/guide/)

## 1. ArchUnitNET architecture tests

### ARCH-001 — Keep transport and dispatch out of synchronous product endpoints
**Error · Implemented.** Product endpoints can use product contracts and PostgreSQL persistence. The request must complete independently of publication. Reject dependencies between discovered endpoint slices and publication components in either direction.

- **Evidence** — Update stages a `ProductUpdateOutboxEntry`; the worker owns the publisher call. [Update](../Products.Api/Products/Update/UpdateProductEndpoint.cs) · [Dispatcher](../Products.Api/Products/Publish/ProductUpdateDispatcher.cs)
- **Examples** — Compliant — Update writes the shared outbox row. Noncompliant — Update calls `IProductEventPublisher` before responding, or the dispatcher calls an Update endpoint method.
- **Enforcement** — Match source ownership and compiled routing and hosting types. Keep transaction and confirmation semantics under VER-003.

### ARCH-002 — Keep shared product data independent of entry points
**Error · Implemented.** Reusable feature data should remain usable by endpoints, persistence, and publishing without pulling in orchestration or web-host types. Check compiled types declared in feature `Shared/`, with route-registration-only composers identified separately.

- **Evidence** — The shared entity, response and durable row each represent data consumed across ownership boundaries. `ProductEndpoints` is a composer and `ProductEntityTag` performs HTTP header formatting. [Product](../Products.Api/Products/Shared/Product.cs) · [Response](../Products.Api/Products/Shared/ProductResponse.cs) · [Outbox row](../Products.Api/Products/Shared/Outbox/ProductUpdateOutboxEntry.cs)
- **Examples** — Compliant — `ProductResponse` holds product values. Noncompliant — `ProductResponse` depends on `HttpContext` or calls a route handler.
- **Enforcement** — Check dynamically discovered shared types for dependencies on ASP.NET Core HTTP handling, endpoint slices and worker orchestration.

### ARCH-003 — Prevent circular dependencies across owners
**Error · Implemented.** Detect cycles between slices and between their owning features, including paths through shared components. Keep the host and the intentional route-registration composers outside the component cycle graph.

- **Evidence** — Feature ownership follows physical paths. The current Products HTTP slices share a CLR namespace, so a namespace graph alone would collapse those owners. [Application layout](../AGENTS.md#application-layout) · [Route composition](../Products.Api/Products/Shared/ProductEndpoints.cs)
- **Examples** — Compliant — two slices reference a neutral contract. Noncompliant — one feature's query references another feature's response and an operation in the second feature calls back into the first.
- **Enforcement** — Build owner graphs from ArchUnitNET's compiled type dependencies and display the source locations forming a cycle. MSBuild rejects cycles in the project-reference graph.

## 2. Declarative repository governance policy

The [versioned JSON policy](../governance/README.md) records the scopes, severity, and remediation for these rules.

### GOV-001 — Keep production source with its owner
**Error · Confirmed.** Put operation code in `Products.Api/Products/<UseCase>/`, reusable product code in `Products/Shared/`, and app-wide code in `Shared/<Capability>/`. Preserve the explicit composition root and persistence boundary.

- **Evidence** — The repository instructions define these boundaries. `ProductEndpoints.cs` composes the product routes and the DbContext and migrations sit under `Shared/Persistence/`. [Application layout](../AGENTS.md#application-layout)
- **Examples** — Compliant — `Products/Shared/ProductPreconditions.cs`, `Products/Shared/ProductEndpoints.cs`. Noncompliant — a new `Controllers/ProductsController.cs` for one slice, or a migration in `Products/Update/`.
- **Enforcement** — Check tracked paths and declared source owners. Permit new use-case and capability names without requiring empty folders.

### GOV-002 — Require an ownership reason for shared code
**Warning · Confirmed, with inferred detection.** Keep slice-specific code in its slice. Shared code can serve several slices, compose their boundaries, or define a contract between owners.

- **Evidence** — Add and Get use `ProductResponse`; Get and Update use `ProductEntityTag`. The durable outbox row is shared across the write, persistence and dispatch paths. [Response](../Products.Api/Products/Shared/ProductResponse.cs) · [ETag](../Products.Api/Products/Shared/ProductEntityTag.cs) · [Outbox row](../Products.Api/Products/Shared/Outbox/ProductUpdateOutboxEntry.cs)
- **Examples** — Compliant — the shared outbox record. Noncompliant — placing an Update-only request parser under `Products/Shared/` with no other ownership reason.
- **Enforcement** — Flag new shared placements with one known owner for review. Allow evidence from composition, runtime registration or persisted contracts as well as direct references.

### GOV-003 — Keep project direction and solution membership explicit
**Error · Confirmed direction, inferred enforcement.** Tests may reference production. Production may depend on reviewed production projects. Every maintained .NET project belongs in the solution and the LikeC4 project map.

- **Evidence** — The solution includes the API and both test projects. The test projects reference the API. The LikeC4 check compares mapped projects and references. [Solution](../Products.slnx) · [Architecture workflow](../.github/workflows/architecture.yml)
- **Examples** — Compliant — tests → API. Noncompliant — API → tests to reuse a fixture, or a new test project omitted from the solution.
- **Enforcement** — Parse solution and evaluated MSBuild project roles and references. Delegate LikeC4 parity to VER-001. Require intentional review of new projects instead of pinning the project count.

### GOV-004 — Organize test source by kind and owning capability
**Error · Confirmed.** Assign executable tests and fixtures to the test project that owns their role. Within the API suite, put executable tests under `UnitTests`, `PropertyTests` or `IntegrationTests` with the use case or shared capability as the next grouping. Put API fixtures, test data and reusable support under `Support`. Classification by property technique can coexist with PostgreSQL execution. [Canonical test layout rules](../governance/repository-policy.json)

- **Evidence** — The physical tree and repository instructions distinguish test kind from execution metadata. [Test layout](../AGENTS.md#application-layout)
- **Examples** — Compliant — `PropertyTests/Update/ProductUpdatePropertyTests.cs` using a fixture under `Support/`. Noncompliant — adding a discoverable test under `Support/Products/` or bringing back a parallel `Products.Api.Tests/Products/` tree.
- **Enforcement** — Check test project paths and the policy link in `AGENTS.md`. Check API test paths and locate discoverable cases through test attributes, including partial classes. Permit sparse folders and existing global namespaces.

### GOV-005 — Require one living specification per feature
**Error · Confirmed · partial guard.** Require `engineering/<feature>/requirements.md` and `verification.md`. Place applicable source, native configuration, and reusable generators under the owning `models/`. Cover invariants, requirement traceability, commands, and known limits in `verification.md`. Resolve inherited requirements at their owner.

- **Evidence** — Five features follow this shape. Main CI checks the old roots and PR filenames, but it does not positively check both required documents or their content. `engineering/verification/` is the documented shared runbook. [Feature index](../README.md#feature-verification-index) · [Layout guard](../.github/workflows/ci.yml)
- **Examples** — Compliant — PROD-01 declares no formal model and names implementation checks. Noncompliant — a new feature with only `models/` or a requirements file buried under `engineering/features/`.
- **Enforcement** — Extend the current guard with feature discovery, unique identifiers, required companion files and structural headings. Reserve the shared runbook directory and permit an explicit no-model rationale.

### GOV-006 — Keep reviews and transient output out of source control
**Error · Confirmed.** Keep approvals and change reviews in the PR and run output in ignored local paths or CI storage. Retain checked-in inputs and deliberate deliverables that a fresh clone must provide.

- **Evidence** — Main CI rejects tracked `pr-review.md` and `pr-summary.md`. The coverage report uses `artifacts/`. The offline outbox visualization, generated model inputs, Bicep documentation and snapshots have documented consumers. [Output policy](../README.md) · [Outbox visualization](../engineering/PROD-04-reliable-product-update-event-publication/models/visualization/README.md) · [Bicep docs workflow](../.github/workflows/bicep-docs.yml)
- **Examples** — Compliant — tracked `models/visualization/review.html` and a temporary `pr-review.md` inside a disposable verification root. Noncompliant — tracking `TestResults/run.trx`, TLC state dumps, or a feature PR summary.
- **Enforcement** — Check the Git index. Use path and artifact-type rules with explicit tracked deliverable allowances.

### GOV-007 — Derive filesystem paths from the current checkout or configured root
**Error · Confirmed.** Scripts and required instructions must work after cloning into a different directory. Literal drive, home, UNC or WSL checkout paths must not be inputs.

- **Evidence** — The LikeC4 runbook derives the WSL location. AUTH scripts resolve the fixture via `$PSScriptRoot`, and Actions uses `runner.temp`. [Portable WSL instructions](../AGENTS.md#preview-before-pushing) · [AUTH model runner](../engineering/AUTH-01-api-key-authentication/models/auth-01/Invoke-Model.ps1)
- **Examples** — Compliant — `Join-Path $PSScriptRoot '../../../../Products.Api.Tests/Support/Authentication/Fixtures/AUTH-01.json'`. Noncompliant — a script importing a fixture from a developer's fixed drive checkout.
- **Enforcement** — Scan path-bearing fields, commands and snippets. Distinguish machine paths from container mount targets, Azure resource IDs, HTTPS URLs and runtime-resolved absolute path arguments.

### GOV-008 — Keep repository file dependencies inside the checkout
**Error · Confirmed portability intent, inferred enforcement.** Required local inputs must resolve inside the tracked tree after normalization. Declare external executables, packages, services or tools explicitly with a reproducible version and acquisition procedure where they are required.

- **Evidence** — Test fixture copies are declared in the test project. The AUTH runner downloads a pinned TLC JAR and checks its hash. The shared governance runner is external. [Test project](../Products.Api.Tests/Products.Api.Tests.csproj) · [AUTH runner](../engineering/AUTH-01-api-key-authentication/models/auth-01/Invoke-Model.ps1) · [Local verification](../engineering/verification/README.md)
- **Examples** — Compliant — a relative path that traverses directories and resolves to a tracked file, or a verified external JAR. Noncompliant — a project import from a sibling checkout, or a required fixture available only under ignored `artifacts/`.
- **Enforcement** — Resolve paths according to the containing format and base directory. Check canonical containment, Git tracking and case. Recognize declared generated inputs with a reproducible producer.

### GOV-009 — Make agent and skill references reproducible and subordinate to repo policy
**Warning · Inferred · current gaps.** Give required skills and helpers a discoverable source, supported revision or version, and setup instructions. Repo policy defines what must be kept in Git. Agent-local workflow guidance can explain how to execute qualification.

- **Evidence** — The Azure Stack skill is tracked and linked. `AGENTS.md` names the Bicep docs skill and provides a repo-native command. The local verification guide links the governance tool on a mutable upstream branch. The visualization names a pinned `pstack-statechart` revision without linking its upstream source. The governance skill still uses a scratch `pr-review.md` input. [Agent instructions](../AGENTS.md) · [Local verification](../engineering/verification/README.md) · [Visualization rebuild](../engineering/PROD-04-reliable-product-update-event-publication/models/visualization/README.md#rebuild)
- **Examples** — Compliant — a checked-in skill link or an external tool pinned to a discoverable revision with setup instructions. Noncompliant — a required verifier found only in an agent's private skill directory, or skill prose directing agents to commit scratch review files.
- **Enforcement** — Check required references in the repository instructions and runbooks against tracked files or declared external tools. Report unresolved access and version metadata during review. Keep optional skills out of required build paths.

## 3. Roslyn analyzer or existing static analysis

### SRC-001 — Prevent direct coupling between slice implementations
**Error · Inferred · baseline exception.** Add, Get, Update and Publish may use their own implementation and reviewed shared contracts. `Program`, the product route composer and persistence mappings have explicit composition responsibilities. Grandfather Add's dependency on Get's route-name constant as a symbol-specific baseline exception.

- **Evidence** — `AddProductEndpoint` uses `GetProductEndpoint.RouteName` for the Location. `ProductEndpoints` registers Add, Get and Update. Identical CLR namespaces and constant inlining make a namespace-only IL check unsuitable. [Add](../Products.Api/Products/Add/AddProductEndpoint.cs) · [Route composition](../Products.Api/Products/Shared/ProductEndpoints.cs)
- **Examples** — Compliant — `ProductEndpoints` calls the three mapping methods. Noncompliant — Update calls an Add handler or shares Add's request validator by referencing its internal type.
- **Enforcement** — Use Roslyn symbol references mapped to physical owners, including constants, base types, attributes and invoked members. Limit exceptions to specific symbols and keep same-owner partial declarations together. Keep ARCH-001 focused on transport and dispatch.

### SRC-002 — Apply namespace guidance only where ownership is explicit
**Warning · Inferred · mixed baseline.** Keep new code in namespaces that reflect its documented owner after agreeing on the namespace convention. Review identity changes affecting EF, reflection, VSTest and verification plans.

- **Evidence** — `ProductsDbContext` physically belongs to app persistence but lives in `Products.Api.Products`. Auth/Versioning omit `Shared` in their namespaces, migrations keep their historical namespace, and tests use the global namespace. The unit test reflects the preconditions type by name. [DbContext](../Products.Api/Shared/Persistence/ProductsDbContext.cs) · [Authentication](../Products.Api/Shared/Authentication/ApiKeyAuthentication.cs) · [Preconditions test](../Products.Api.Tests/UnitTests/Update/ProductPreconditionsTests.cs)
- **Examples** — Compliant — a new tracing type uses `Products.Api.Shared.Observability`. Noncompliant — a new app-wide authentication handler declares a product Update namespace without a compatibility reason.
- **Enforcement** — Use existing IDE0130 if the project approves a usable path mapping. Otherwise prefer a scoped Roslyn warning for approved mappings. Baseline specific existing identities and exclude generated migration source. Preserve actual test identity with VER-006.

### SRC-003 — Use the clock owned by the decision
**Error · Confirmed.** Use injected `TimeProvider` for application timing and retain PostgreSQL time for durable outbox decisions across workers. Keep independent real-time test watchdogs available.

- **Evidence** — The dispatcher delays with `TimeProvider`. The outbox uses `statement_timestamp()` for due time, leases and settlement. [Time ownership](../AGENTS.md#time-ownership) · [Dispatcher](../Products.Api/Products/Publish/ProductUpdateDispatcher.cs) · [Outbox store](../Products.Api/Products/Publish/ProductUpdateOutbox.cs)
- **Examples** — Compliant — poll using the injected clock and calculate a durable lease in PostgreSQL. Noncompliant — compute lease eligibility from `DateTimeOffset.UtcNow` on each API host.
- **Enforcement** — Apply existing banned-symbol analysis where practical, scoped to application time-dependent code. Use VER-003 for the meaning of database time and claim fencing.

## 4. Existing verification mechanisms

### VER-001 — Keep LikeC4 valid and synchronized with project relationships
**Error · Confirmed · active.** Validate the checked-in model with zero warnings and verify exactly one correct project mapping per project plus the scanned project-reference edges. Require architectural review of runtime relationships that cannot be derived from project files.

- **Evidence** — The architecture workflow validates, exports, and compares `csproj` metadata and relationships. The SchemaSpy job independently generates the schema from the API migrations. [Workflow](../.github/workflows/architecture.yml) · [Architecture instructions](../AGENTS.md#architecture-diagrams)
- **Examples** — Compliant — a new project and its project reference receive a matching model element and edge. Noncompliant — a project is mapped twice or a model edge survives removal of its project reference.
- **Enforcement** — Keep the current LikeC4 validator and project comparison. Review model updates for added services, data stores and runtime calls.

### VER-002 — Verify local documentation paths and anchors
**Error · Confirmed · active for Markdown links.** Resolve local links relative to the document and check the target and supported anchor with Linux case sensitivity. Require tracked content or a declared generated destination.

- **Evidence** — Main CI runs Lychee offline for repository links. PR #9 passed that check. Filenames in code fences, scripts and structured manifests need format-aware checks such as GOV-008 and VER-005. [Link check](../.github/workflows/ci.yml)
- **Examples** — Compliant — a verification table links to a real requirement anchor in `requirements.md`. Noncompliant — it links to a removed `engineering/features/` path or wrong-case test file.
- **Enforcement** — Keep Lychee on pull requests. Check external URLs separately as optional warnings where transient network or access would make a merge gate unreliable.

### VER-003 — Preserve production-engine persistence and outbox guarantees
**Error · Confirmed · active implementation tests with formal qualification.** Preserve real PostgreSQL migrations, compare-and-set, atomic event staging, reclaimable leases, fenced settlement, and confirmation-aware retries. Use one lazy assembly container with isolated case databases and fresh hosts as documented.

- **Evidence** — The API writes and commits the product and outbox row together. Different DB sessions exercise rollback and competing writes. Dispatch tests cover claim takeover and restart. Versioning deliberately stops a dedicated container. [Update](../Products.Api/Products/Update/UpdateProductEndpoint.cs) · [Outbox tests](../Products.Api.Tests/IntegrationTests/Publish/ProductOutboxTests.cs) · [Dispatch tests](../Products.Api.Tests/IntegrationTests/Publish/ProductOutboxDispatchTests.cs) · [Version test](../Products.Api.Tests/IntegrationTests/Shared/Versioning/VersionEndpointTests.cs)
- **Examples** — Compliant — test the stale writer against a real database and assert the committed rows. Noncompliant — replace the test with SQLite or fake EF, or publish from inside the write transaction.
- **Enforcement** — Run the existing full .NET suite and applicable formal and mutation plans. Compare repository requirements for bounded model results and test-host publisher assertions. Qualify any future live adapter separately before claiming hosted delivery.

### VER-004 — Preserve the product route authorization contract
**Error · Confirmed · active.** Protect Add, Get, and Update behind the shared API-key group. Keep public routes limited to their documented contracts. Verify both denial and the absence of protected side effects.

- **Evidence** — `ProductEndpoints` sets the scheme and OpenAPI requirement. AUTH tests exercise real middleware, startup policy and PostgreSQL. AUTH-01 documents restart-based revocation and no automatic expiry. [Route group](../Products.Api/Products/Shared/ProductEndpoints.cs) · [AUTH verification](../engineering/AUTH-01-api-key-authentication/verification.md) · [AUTH contract tests](../Products.Api.Tests/IntegrationTests/Shared/Authentication/ProductAuthenticationContractTests.cs)
- **Examples** — Compliant — invalid credentials return 401 before a protected write. Noncompliant — a new product write is mapped outside the protected group and accepts an anonymous request.
- **Enforcement** — Extend existing runtime HTTP and OpenAPI contract tests and the scoped AUTH case matrix when routes change. Keep the existing TLC model check and model-derived fixture comparison within their declared scope.

### VER-005 — Keep each formal model and derived input traceable and reproducible
**Error · Confirmed · mixed local and hosted enforcement.** Resolve requirement and property IDs, native entry points, generated paths, checker configuration and hashes using each model's format. Require deterministic regeneration and the declared backend check where applicable. Keep model scope separate from implementation and hosted acceptance.

- **Evidence** — AUTH checks TLC, its generated projection and deterministic scenario design in CI. PROD-03 and PROD-04 declare literate models and local commands, including generated native sources and scoped manifests. `.gitattributes` preserves bytes required by verification records. [AUTH model check](../.github/workflows/ci.yml) · [PROD-03 verification](../engineering/PROD-03-update-product/verification.md) · [PROD-04 verification](../engineering/PROD-04-reliable-product-update-event-publication/verification.md) · [Checkout byte rules](../.gitattributes)
- **Examples** — Compliant — edit the authoritative literate source, regenerate the native model, and update the reviewed manifest. Noncompliant — hand-edit generated TLA+ or remove a required invariant from the checker configuration while keeping the old claim.
- **Enforcement** — Use existing AUTH checks and shared literate extraction, manifest validation, and native Quint/TLC tools. Prefer adding the inexpensive deterministic checks to PR CI after bootstrapping the tools. Keep longer state-space and mutation runs scoped by the approved plan. Accept native and literate model formats.

### VER-006 — Bind obligations and mutation claims to executed test identities
**Error · Confirmed · selector gap to review.** Require the named case or an explicitly approved replacement to be discovered and executed. Compare selected tests, affected files, risk threshold, and attributed critical outcomes with the reviewed plan. A green run with missing cases cannot satisfy the obligation.

- **Evidence** — AUTH summary matches exact case markers to TRX. The PROD-04 frozen plan lists named cases and a governed mutation gate. Its regression list contains `ProductUpdatePropertyTests`, while the Stryker selector still names `ProductUpdateTests` and excludes that property class. The existing qualification deliberately preserved the selected mutation population during the move. Confirm whether the property test belongs in mutation scope and document the disposition. [AUTH summary](../engineering/AUTH-01-api-key-authentication/models/auth-01/Write-CheckSummary.ps1) · [PROD-04 mutation scope](../engineering/PROD-04-reliable-product-update-event-publication/verification.md#mutation-scope) · [Stryker settings](../Products.Api.Tests/Support/Mutation/stryker-prod04.json)
- **Examples** — Compliant — rename a test and update every exact-case reference and relevant selector with replacement evidence. Noncompliant — rename a case and let an old filter silently select zero tests or drop an obligation that the plan requires.
- **Enforcement** — Use discovery and native TRX plus the shared Run/Check tool and Stryker JSON. Validate named critical mutation attribution and the approved 95% threshold for the PROD-04 scope through governance. A Stryker `break` value of zero is not itself a policy failure where the external checker applies the approved threshold.

### VER-007 — Verify test classification from discovered metadata
**Error · Confirmed.** Require `Execution=PostgreSql` on Docker-backed cases and `TestKind=Property` for property cases under the adopted layout. Retain the ability to discover and run unit tests without a database. Keep property seeds and case counts reproducible where policy requires them.

- **Evidence** — Both property suites inherit PostgreSQL metadata through their base, the isolation test applies it directly, and the assembly fixture starts lazily. Property suites tag themselves and run FsCheck from ordinary xUnit facts. [Test base](../Products.Api.Tests/Support/Persistence/ProductEndpointTest.cs) · [Property test](../Products.Api.Tests/PropertyTests/Update/ProductUpdatePropertyTests.cs) · [Isolation test](../Products.Api.Tests/IntegrationTests/Shared/Persistence/PostgreSqlIsolationTests.cs)
- **Examples** — Compliant — a property case carries both traits through direct and inherited metadata. Noncompliant — a unit case starts Docker or a database-dependent property test loses its execution trait.
- **Enforcement** — Use the existing xUnit/VSTest discovery and filtered runs to verify real metadata and nonempty selections. Check effective inherited traits instead of relying on folder names or a particular property attribute.

### VER-008 — Keep Bicep snapshot, documentation and tests in sync
**Error · Confirmed · active.** Use the same entrypoint list for local generation and CI. Keep production and preview stack templates, documentation and test snapshots coherent when Bicep changes.

- **Evidence** — Bicep docs CI calls the repository script in check mode. Main CI restores, lints, builds and validates infrastructure snapshots and executes Pester and PostgreSQL preview isolation. [Bicep docs workflow](../.github/workflows/bicep-docs.yml) · [Generation script](../infra/Update-BicepDocs.ps1) · [Main CI](../.github/workflows/ci.yml)
- **Examples** — Compliant — add a deployment entrypoint to the common generation and validation scope. Noncompliant — change a parameter while retaining stale generated documentation and a stale snapshot.
- **Enforcement** — Keep the existing Bicep docs check, native Bicep validation, Pester suite and preview-isolation check. Review trigger coverage when entrypoints or input paths change.

### AVM-001 — Use published Azure Verified Modules instead of local implementations

**Error · Implemented.** Local Bicep modules must use a pinned Azure Verified Module for each Azure resource type that has a published Bicep AVM. The check covers new module files before they are referenced, as well as approved entry points when another module invokes them.

- **Evidence** — The existing deployment uses pinned AVMs and includes a custom workbook for a resource type without a published match. [Azure infrastructure](../infra/README.md#avm-first) · [Microsoft AVM resource catalog](https://azure.github.io/Azure-Verified-Modules/indexes/bicep/bicep-resource-modules/)
- **Examples** — Compliant — a wrapper calls the published storage account AVM. Noncompliant — a local module declares a new `Microsoft.Storage/storageAccounts` resource.
- **Enforcement** — Main CI compares local module resource types from the Bicep deployment graph with the published AVM catalog. [Scope and entry points](../governance/avm-first.json) · [CI workflow](../.github/workflows/ci.yml)

## 5. CI or repository protection mechanisms

### CI-001 — Require the applicable checks before merging to main
**Error · Inferred mechanism for confirmed CI intent · current protection gap.** Enforce a pull request and successful required checks for the exact revision being merged. Configure bypass access explicitly.

- **Evidence** — API, infrastructure, architecture, schema and Bicep documentation checks ran on PR #9. GitHub reported `main` as unprotected and returned no effective branch rules during this review. Bicep docs is path-filtered, and publishing and coverage badge jobs are main-only. [PR #9](https://github.com/SoucianceEqdamRashti/validateagents/pull/9) · [Bicep docs triggers](../.github/workflows/bicep-docs.yml)
- **Examples** — Compliant — an API PR must pass the applicable checks, and the gate records when a path-scoped check is inapplicable. Noncompliant — a direct push or failed verification can reach `main`.
- **Enforcement** — Use a GitHub ruleset or required checks with a stable PR status from the intended CI source. Require always-scheduled checks or an always-reported aggregation that evaluates conditional results. Avoid treating a permanently pending path-filtered check as required. Verify plan availability and ownership with a repository admin. [GitHub ruleset controls](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets)

### CI-002 — Require independent review for verification changes
**Error · Confirmed review intent · current enforcement gap.** A change that weakens policy, requirements, model assertions, tests, discovery or workflow gates needs an explicit approved decision and replacement evidence where applicable.

- **Evidence** — The coverage policy forbids silent threshold, obligation, requirement, invariant and assertion weakening and requires identified native evidence. The repository has no tracked CODEOWNERS file and the API returned no effective rules for `main`. [Coverage policy](../coverage-policy.yaml) · [Review instructions](../AGENTS.md#local-verification-and-review)
- **Examples** — Compliant — a reviewed policy change explains a scope decision and reruns the affected gate. Noncompliant — add `continue-on-error`, narrow a critical filter, remove a failure assertion, or replace the required workflow without approval.
- **Enforcement** — Route changes in workflows, coverage policy, verification scripts, manifests, tests and agent instructions to independent owners. Protect owner assignments and gate definitions. Compare the PR with the base for detectable changes such as lowered thresholds, deleted cases, skips, suppressions, relaxed triggers or a no-op runner. Use owner review for semantic weakening that a diff check cannot establish.

### CI-003 — Require useful artifacts for successful verification runs
**Error · Confirmed · partial guard.** Require the named native results for each successful applicable job. On failure, retain whatever diagnostics were produced and preserve the original failure status.

- **Evidence** — Main CI uploads TRX, coverage and AUTH evidence, plus Pester and the preview-isolation log. Architecture uploads validation output. Preview and release bind package tests to a recorded commit. Several diagnostic uploads warn on missing files, so they do not prove every expected file was produced. [Main CI](../.github/workflows/ci.yml) · [Architecture](../.github/workflows/architecture.yml) · [Release](../.github/workflows/release.yml)
- **Examples** — Compliant — successful API verification produces a parseable, nonempty TRX for the tested checkout and uploads it. Noncompliant — the check is green even though Pester produced no XML or the successful job uploaded only a log alongside a missing required file.
- **Enforcement** — Check required files individually on successful applicable paths and preserve best-effort uploads for failure paths. Bind evidence to the tested checkout. Keep release and preview artifacts sanitised and maintain provenance through deployment.

### CI-004 — Preserve the Azure approval and environment boundaries
**Error · Confirmed · active.** Bind deployment and publication to the reviewed commit and freshly recomputed Azure plan hash. Keep preview separate from live and require explicit authorization for Azure resource removal.

- **Evidence** — Release mode requires a manual dispatch with an approved plan and exact commit for apply. Branch preview gates package and deployment on the reviewed inputs and uses a separate environment. The Stack tooling implements reviewed plan validation and the repository has Pester coverage. [Release workflow](../.github/workflows/release.yml) · [Preview workflow](../.github/workflows/branch-preview.yml) · [Code review rules](../AGENTS.md#code-review-rules)
- **Examples** — Compliant — a push to main previews and an approved dispatch with a matching fresh hash can apply. Noncompliant — automatic apply on main push or Azure publication from an unreviewed branch SHA.
- **Enforcement** — Keep existing plan validation and Pester checks. Protect workflows and environment settings. Review event, token, OIDC, approval, resource-management and failure paths whenever the deployment graph changes.

### CI-005 — Keep workflow dependencies and permissions explicit
**Error · Confirmed practice, inferred automated enforcement.** Pin third-party actions to reviewed immutable revisions and give jobs only the permissions needed for their role. Keep PR verification read-only.

- **Evidence** — Main CI and architecture use SHA-pinned actions with read-only verification permissions. Publication and Azure jobs declare write or OIDC capabilities at the job boundary. [Main CI](../.github/workflows/ci.yml) · [Architecture](../.github/workflows/architecture.yml) · [Azure release](../.github/workflows/release.yml)
- **Examples** — Compliant — a SHA-pinned checkout with credential persistence disabled in a PR check. Noncompliant — a floating action tag or a read-only verification job granted `contents: write` without a reviewed need.
- **Enforcement** — Use GitHub Actions policy where available and workflow static checks for pins, explicit permissions and unexpected release or PR trigger changes. Review tool version changes alongside generated outputs and receipts.

## Adoption order for review

1. **Protect the existing signal.** Confirm GitHub protection options and review ownership, then adopt CI-001 through CI-003. Extend the existing tracked-file layout and link checks with GOV-004 through GOV-008. Fail new confirmed violations and resolve specific baseline exceptions through review.
2. **Verify the traceability gaps.** Decide whether the excluded property class belongs in the existing mutation scope and record that decision. Make the external qualification tool instructions reproducible. Consider running fast model extraction and manifest checks in CI before adding runtime-heavy checks.
3. **Prove the code rules against the baseline.** Agree on exact allowed dependencies and which symbols represent each owner. Start with the narrow compiled-type rules. Try source-aware slice checks and namespace guidance after confirming they select the intended code and preserve migration, reflection and test identities.

Use a purpose-built compliant and noncompliant example for each new check before enabling it. For current exceptions, record the affected symbols or paths, rationale, and an owner or review point. Keep the existing formal, runtime, database and deployment checks in place while adding structural checks.
