# Verify AUTH-01

[Final verification results](../pr-summary.md)

[AUTH-01](../requirements.md) defines 16 approved endpoint and credential pairs. The [bounded TLA+ model](../models/auth-01/Auth01.tla) derives authorization from the delivered header values and the allowlist. It also models binding, handler entry, product reads and writes, and response completion. Its [TLC configuration](../models/auth-01/Auth01.cfg) checks safety, eventual completion, and deadlock. The 16 approved pairs are a projection of the generic input domain with valid product input and an existing lookup target.

From the solution directory, use PowerShell 7 and Java 17 or later to check the model and compare the generated fixture to the checked-in copy.

```powershell
./engineering/features/AUTH-01-api-key-authentication/verification/Invoke-Model.ps1
```

The command downloads and verifies the pinned TLC jar. Use `-TlcJar <path>` with an existing copy of the same jar. To regenerate the fixture after an approved change, run the following command. [TLA+ tools v1.7.4](https://github.com/tlaplus/tlaplus/releases/tag/v1.7.4)

```powershell
./engineering/features/AUTH-01-api-key-authentication/verification/Invoke-Model.ps1 -UpdateFixture
```

The [model manifest](../models/auth-01/manifest.json) records the bounds, assumptions, fairness, and requirement mapping. To rerun the abstract model mutations in separate generated directories, pass the same pinned jar to the mutation runner. The [formal verification report](model-verification.json) records the observed outcomes.

```powershell
./engineering/features/AUTH-01-api-key-authentication/models/auth-01/Test-ModelMutations.ps1 -TlcJar TestResults/auth-01/tla2tools.jar
```

[The exporter](Export-Scenarios.ps1) reads the approved projection from TLC's state dump. It requires a unique outcome per approved ID and writes the [fixture](../../../../Products.Api.Tests/Shared/Authentication/Fixtures/AUTH-01.json) in stable order. The [PostgreSQL tests](../../../../Products.Api.Tests/Shared/Authentication/ProductAuthenticationTests.cs) use the fixture's status, handler-access flag, and write-effect flag. With Linux Docker reachable, run the solution tests and collect the same TRX report consumed by Main CI.

```powershell
dotnet test Products.slnx --configuration Release --logger 'trx;LogFileName=api.trx' --results-directory TestResults
```

The [test design](../test-design/test-plan.json) links the bounded domain and model properties to executable obligations. Run the deterministic generator in check mode to verify the selected cases and design coverage report against the model inputs.

```powershell
python engineering/features/AUTH-01-api-key-authentication/test-design/generate-auth-cases.py --check
```

The [Main CI application check](../../../../.github/workflows/ci.yml) validates the generated design, reports the checked-out commit and model and test outcomes, and lists one result per approved scenario. A missing, skipped, duplicate, or failed result fails the check. The `auth-01-tlc-log` and `auth-01-trx-report` artifacts contain the available TLC log and .NET TRX report.

For local implementation mutation, follow the [local verification workflow](../../../verification/README.md) with one reviewed affected-code scope and the stock Stryker runner. The [feature summary](../pr-summary.md) records the final outcomes.
