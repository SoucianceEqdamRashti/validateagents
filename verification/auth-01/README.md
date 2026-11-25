# Verify AUTH-01

[AUTH-01](../../docs/requirements/AUTH-01.md) defines 16 endpoint and credential pairs. The [TLA+ model](Auth01.tla) starts in one pending state for each pair and decides whether the request reaches the handler and whether a product is created. Its [TLC configuration](Auth01.cfg) checks three safety invariants and that each request eventually gets a decision. The create input and target for lookup are valid for the modeled request.

From the solution directory, use PowerShell 7 and Java 17 or later to check the model and compare the generated fixture to the checked-in copy.

```powershell
./verification/auth-01/Invoke-Model.ps1
```

The command downloads and verifies the pinned TLC jar. Use `-TlcJar <path>` with an existing copy of the same jar. To regenerate the fixture after an approved change, run the following command. [TLA+ tools v1.7.4](https://github.com/tlaplus/tlaplus/releases/tag/v1.7.4)

```powershell
./verification/auth-01/Invoke-Model.ps1 -UpdateFixture
```

[The exporter](Export-Scenarios.ps1) reads terminal decisions from TLC's state dump. It requires a unique outcome per approved ID and writes the [fixture](../../Products.Api.Tests/Fixtures/AUTH-01.json) in stable order. The [PostgreSQL tests](../../Products.Api.Tests/ProductAuthenticationTests.cs) use the fixture's status, handler-access flag, and write-effect flag. With Linux Docker reachable, run the solution tests and collect the same TRX report consumed by Main CI.

```powershell
dotnet test Products.slnx --configuration Release --logger 'trx;LogFileName=api.trx' --results-directory TestResults
```

The [Main CI application check](../../.github/workflows/ci.yml) reports the checked-out commit, model and test outcomes, and one row per approved scenario. A missing, skipped, duplicate, or failed result fails the check. The `auth-01-tlc-log` and `auth-01-trx-report` artifacts contain the available TLC log and .NET TRX report.
