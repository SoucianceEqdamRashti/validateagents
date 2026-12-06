# Verify AUTH-01

[Verification results and before-and-after comparison](../../engineering/features/AUTH-01-api-key-authentication/pr-summary.md)

[AUTH-01](../../engineering/features/AUTH-01-api-key-authentication/requirements.md) defines 16 approved endpoint and credential pairs. The [bounded TLA+ model](../../engineering/features/AUTH-01-api-key-authentication/models/auth-01/Auth01.tla) derives authorization from the delivered header values and the allowlist. It also models binding, handler entry, product reads and writes, and response completion. Its [TLC configuration](../../engineering/features/AUTH-01-api-key-authentication/models/auth-01/Auth01.cfg) checks safety, eventual completion, and deadlock. The 16 approved pairs are a projection of the generic input domain with valid product input and an existing lookup target.

From the solution directory, use PowerShell 7 and Java 17 or later to check the model and compare the generated fixture to the checked-in copy.

```powershell
./verification/auth-01/Invoke-Model.ps1
```

The command downloads and verifies the pinned TLC jar. Use `-TlcJar <path>` with an existing copy of the same jar. To regenerate the fixture after an approved change, run the following command. [TLA+ tools v1.7.4](https://github.com/tlaplus/tlaplus/releases/tag/v1.7.4)

```powershell
./verification/auth-01/Invoke-Model.ps1 -UpdateFixture
```

The [model manifest](../../engineering/features/AUTH-01-api-key-authentication/models/auth-01/manifest.json) records the bounds, assumptions, fairness, and requirement mapping. To rerun the abstract model mutations in separate generated directories, pass the same pinned jar to the mutation runner. The [formal verification report](../../engineering/verification/model-verification.json) records the observed outcomes.

```powershell
./engineering/features/AUTH-01-api-key-authentication/models/auth-01/Test-ModelMutations.ps1 -TlcJar TestResults/auth-01/tla2tools.jar
```

[The exporter](Export-Scenarios.ps1) reads the approved projection from TLC's state dump. It requires a unique outcome per approved ID and writes the [fixture](../../Products.Api.Tests/Shared/Authentication/Fixtures/AUTH-01.json) in stable order. The [PostgreSQL tests](../../Products.Api.Tests/Shared/Authentication/ProductAuthenticationTests.cs) use the fixture's status, handler-access flag, and write-effect flag. With Linux Docker reachable, run the solution tests and collect the same TRX report consumed by Main CI.

```powershell
dotnet test Products.slnx --configuration Release --logger 'trx;LogFileName=api.trx' --results-directory TestResults
```

The [test design](../../engineering/features/AUTH-01-api-key-authentication/test-design/test-plan.json) links the bounded domain and model properties to executable obligations. Run the deterministic generator in check mode to verify the selected cases and design coverage report against the model inputs.

```powershell
python engineering/features/AUTH-01-api-key-authentication/test-design/generate-auth-cases.py --check
```

The [Main CI application check](../../.github/workflows/ci.yml) validates the generated design, reports the checked-out commit and model and test outcomes, and lists one result per approved scenario. A missing, skipped, duplicate, or failed result fails the check. The `auth-01-tlc-log` and `auth-01-trx-report` artifacts contain the available TLC log and .NET TRX report.

For local implementation mutation, use the shared Run and Check workflow with one reviewed affected-code scope and the stock Stryker runner. Historical AUTH score and archived evidence are linked from the feature summary.

## Historical AUTH-01 test summary

The recorded AUTH-01 verification through the Stryker MTP rerun contains **2,332 case executions** across xUnit and Pester. This includes repeated runs and deliberate failures from RED and mutation checks. That checkout contains 36 xUnit cases and 24 Pester cases. AUTH-01 added nine named xUnit methods, including one FsCheck property, for a net increase of eight methods and twelve cases.

| Test type | Recorded evidence |
| --- | --- |
| ASP.NET Core and PostgreSQL integration tests | 1,075 xUnit executions from TRX reports. The final suite includes all 16 approved AUTH-01 scenarios. |
| Infrastructure workflow tests | 24 hosted Pester cases passed. |
| Instrumented implementation mutation tests | 1,224 xUnit executions across 34 full Stryker MTP sessions, plus nine focused executions. Stryker killed 31 of 34 mutants. The policy score was 96.875% after two reviewed equivalence exclusions. |
| Direct implementation mutation checks | 109 candidate builds, with 86 executable and 23 compiler-rejected. Their recorded xUnit executions are included in the TRX subtotal. |
| Bounded model and model mutations | 45 TLC runs, comprising seven unmutated checks and 38 mutant executions. The final model explored 22,000 distinct states and detected all 13 controlled model mutations. |
| Property-based tests | 240,003 recorded FsCheck trials, including three intentional falsifications. FsCheck runs within xUnit. |
| Deterministic model-based tests | 73,667 recorded HTTP requests across repeated matrix runs. The 5,776 distinct designed requests cover all 26,257 feasible four-way interactions. The matrix runs within xUnit. |

The approved local policy sets risk-based mutation thresholds of 70%, 80%, 90% and 95%. See the [AUTH-01 summary](../../engineering/features/AUTH-01-api-key-authentication/pr-summary.md) and [local verification workflow](../../engineering/verification/verification-architecture-review/migration-review.md). Hosted qualification and deployment approval remain pending.

## What the AUTH-01 tests cover

A standard `401`/`201` test tells you that **one denied key was rejected and one allowed key could create a product**. The AUTH-01 suite also checks which credentials are accepted, which stage handles the request, what happens in the database, and whether the tests catch changes that break those rules.

| Dimension | States and behavior tested | What a basic `401`/`201` pair could miss |
| --- | --- | --- |
| Allowlist configuration | No keys, only key A, only key B, or both. Focused cases cover duplicate digests, unsupported digest formats, and restarting after key rotation. | An old key still works after removal, or a malformed configuration entry causes a valid key to stop working. |
| Request header | Missing, empty, unknown, malformed, padded, joined, or repeated values, plus different casing of the header name. | The app accepts two values because one is valid, accepts a malformed key whose digest is configured, or rejects a lowercase header name. |
| Endpoint and processing order | GET for an existing or missing product, POST with valid or invalid data, and malformed JSON with and without a key. Public health and version routes are checked separately. | A denied request gets `400` because JSON binding ran first, GET applies a different access rule from POST, or a public route starts requiring a key. |
| Response and database effects | Denials have the expected `ApiKey` challenge and an empty body. Denied requests issue zero product database commands. Successful creates add the expected row and advance the ID sequence. | The response says `401` after a database operation already ran, or says `201` without the expected write. |

### How the test types fit together

- **Focused integration and model-scenario tests** exercise the ASP.NET Core pipeline and PostgreSQL with specific cases, including key rotation, authentication before JSON binding, and successful creation. The model fixture supplies explicit expected outcomes for its scenarios.
- **The deterministic matrix** runs 5,776 fixed requests across the four allowlists. It varies the route, body or lookup target, header name, and header values. Each row has an expected HTTP status and database command count. Failures identify the allowlist and row.
- **The FsCheck property test** samples 20,000 trials, each with a GET and a POST. It varies header casing, string length, character position, and repeated values. An independent rule predicts access for each trial. The test checks the responses, verifies that denials issue zero product database commands, and checks that storage stays unchanged across the run.
- **Stryker checks whether the tests detect changes to the authentication code.** It changes that code in an isolated build and reruns the suite. The recorded run caught 31 of 34 runnable changes. One survivor removed temporary key-buffer clearing, which leaves HTTP responses and database state unchanged. That result shows a limit of what these tests observe.

For example, send the same **valid product body** first with one allowed key, then with that key plus a second header value. The first request must return `201` and save a product. The second must return `401` and issue zero database commands. That comparison catches a bug where the app accepts any matching value in the header even if both tests in a basic `401`/`201` pair still pass.
