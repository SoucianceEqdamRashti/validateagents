# Products API

[![Main CI](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml/badge.svg?branch=main&event=push)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml)
[![Bicep documentation](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml/badge.svg)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml)
[![API line coverage](https://github.com/SoucianceEqdamRashti/validateagents/blob/coverage-badge/badge_linecoverage.svg?raw=true)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml?query=branch%3Amain)

Run from this directory with a .NET SDK that supports targeting .NET 10 and the ASP.NET Core 10 runtime. Set the `ConnectionStrings__Products` environment variable to a PostgreSQL connection string before starting the API. The configured database user needs permission to apply EF Core migrations at startup.

```powershell
dotnet run --project Products.Api
```

The development server listens at http://localhost:5090. See [Products.Api.http](Products.Api/Products.Api.http) for example requests.

| Method and route | Behavior |
| --- | --- |
| `POST /api/products` | Accepts a JSON body with `name` and `price`. Returns `201 Created` with the product and its `Location`. Invalid input returns `400 Bad Request`. |
| `GET /api/products/{id}` | Returns the product and its current strong `ETag` with `200 OK` or returns `404 Not Found`. |
| `PUT /api/products/{id}` | Replaces the product's name and price when `If-Match` matches the current version. Returns `204 No Content` after the update. |
| `GET /health` | Returns `200 OK` when the application can query PostgreSQL, or `503 Service Unavailable` when the database check fails. |
| `GET /version` | Returns `200 OK` with JSON containing only `commitSha`. GitHub release packages report the full source commit SHA. Local builds without release metadata report `"unknown"`. This endpoint does not query PostgreSQL. |

Names must contain 1–200 characters and cannot be blank. The API trims surrounding whitespace before saving. Prices are nonnegative decimals. Each product receives an integer ID.

All Products routes require `X-API-Key`. For local development, obtain a key through your secret store and set `Authentication__ApiKey__KeyHashes__0` to the lowercase SHA-256 digest of its exact ASCII text before starting the app. Use successive indexes for additional keys. Set the HTTP client's private `apiKey` variable to the caller key when using the example requests. Health, version, and development OpenAPI remain anonymous. [AUTH-01](docs/requirements/AUTH-01.md) · [Azure provisioning and rotation](infra/README.md#github-actions-release)

To update a product, copy the quoted `ETag` from GET into `If-Match` and send both fields. A validated PUT targeting a missing product returns `404`. An existing product requires `If-Match` or the API returns `428`. Invalid input, a malformed header, or a wildcard returns `400`. A valid list needs at least one strong match. If the version changes before the write or none of the supplied tags match, the API returns `412`. Retrieve the current representation and ETag before resubmitting. A successful PUT consumes the version, even if the submitted values are identical.

The initial migration creates the Products schema in PostgreSQL. Existing SQLite data requires a separate data transfer.

Run the integration tests with `dotnet test Products.slnx` while a Linux Docker daemon is reachable. Each test starts and disposes its own PostgreSQL 17 container. The restart test starts two API hosts against the same container and checks that the initial migration was applied.

## Continuous integration

[Main CI](.github/workflows/ci.yml) runs on pull requests targeting `main`, on pushes to `main`, and on manual dispatch. It restores, builds, and tests the API using PostgreSQL Testcontainers. After those checks pass, it restores, lints, and compiles Bicep, validates the checked-in snapshot, runs the mocked stack workflow tests, and checks the generated Markdown and HTML for freshness. The snapshot uses a synthetic Azure context.

Open the Main CI run's **Summary** in GitHub Actions to see API line and branch coverage and the class breakdown. The same run retains the full HTML report as the `api-coverage-html` artifact.

The application check also verifies AUTH-01 with TLC and the PostgreSQL integration suite. The summary shows one result per AUTH-01 scenario. The `auth-01-tlc-log` and `auth-01-trx-report` artifacts retain the available TLC log and .NET test report. [AUTH-01 verification commands](verification/auth-01/README.md)

The API badge shows line coverage from the latest successful `main` run that published to the `coverage-badge` branch.

## AUTH-01 test summary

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

The approved coverage policy sets a 95% mutation target. The verification report records the mutation scope, exact case counts, and remaining acceptance evidence. Deployment awaits explicit approval. [Verification report](engineering/verification/README.md) · [Count audit](engineering/verification/test-counts.json) · [Per-mutant counts](engineering/verification/stryker-mtp-counts.json) · [Verification branch CI](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml?query=branch%3Acodex%2Fauth-01-verification-20261129)

## Azure release

Every push to `main` runs an Azure what-if through the [release workflow](.github/workflows/release.yml). Review the plan artifact and copy the plan hash and full commit SHA from the run summary. To approve deployment, manually run **Release Products to Azure** on `main` with both values. The workflow checks the commit SHA and compares the approved hash with a fresh Azure preview before deploying. An approved release tests and publishes the API, then verifies that `/health` can query PostgreSQL and `/version` reports the approved commit.

After readiness passes, the workflow sends a read-only Products API request and runs the deployed Azure Monitor workbook's API request, PostgreSQL capacity, and PostgreSQL connection queries. Each query uses the workbook's Log Analytics workspace and a time range starting just before the probe. The verifier retries empty panes every 30 seconds for up to 30 attempts. If a pane stays empty, the verification step fails and names the missing signals. See the [infrastructure setup](infra/README.md) for release configuration and the workbook.

### Deployment findings

The [workbook filter release](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45280010313) reconciled all 23 managed resources, published the API, and verified fresh API and PostgreSQL telemetry. An independent `/health` check returned `200 Healthy`. The [earlier end-to-end telemetry release](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45237902992) confirmed the Azure OIDC refresh worked and all three telemetry panes passed on attempt 10.

| Issue and action that exposed it | Finding and consequence | Carry forward |
| --- | --- | --- |
| The first GitHub preview attempted Azure login using the federated subject defined in Bicep. | Entra rejected the login and reported the subject GitHub actually sent, including immutable owner and repository IDs. Deployment could not start until the credential matched that subject. | Use the exact issuer, audience, and subject. Bootstrap GitHub OIDC once and keep the release identity separate from the App Service and database bootstrap identities. |
| A GitHub what-if completed while Azure skipped nested App Service, PostgreSQL, and workbook evaluations. | Runtime references prevented Azure from resolving some module inputs during preview. A later plan showed potential detaches even though the resources were still declared in Bicep. | Inspect skipped evaluations and detaches before approving a plan. Pass resolvable resource IDs and the existing bootstrap principal ID where Azure needs them. |
| An approved Azure CLI update succeeded, but the stack wrapper tried to parse the response. | Azure CLI wrote confirmation text before its JSON response, causing a false deployment failure. | Validate the reviewed plan hash before supplying `--yes`. Keep the regression that exercises CLI confirmation output. |
| The private bootstrap connected to PostgreSQL and created the app role, then tried to verify its Entra mapping. | The live Entra extension exposed a different result column name, so database setup stopped after role creation. | Alias the extension result columns explicitly and make bootstrap safe to rerun after partial completion. |
| Azure completed an update, and the workflow compared operations and live properties with what-if. | Some updates returned `Created`, and provider-normalized properties differed from preview values. The API publish stayed blocked even though Azure retained all resources and reported no remaining changes. | Use managed resource membership and definite post-deploy what-if results to reconcile resources. Keep failures, removals, and unexpected operations visible and blocking. |
| After a successful publish, a live API probe and workspace queries returned data at different times. | `/health` proved database connectivity while API and PostgreSQL telemetry arrived on separate ingestion schedules. | Keep readiness and telemetry as separate checks. Verify the real workbook queries against fresh data and allow a bounded ingestion window. |
| The telemetry step requested Azure access tokens after a long stack deploy and API publish. | The initial GitHub OIDC assertion had expired. The stack and API were healthy, but the workflow failed before it could query telemetry. | Refresh Azure OIDC login immediately before the telemetry check so the verifier can acquire its ARM and Log Analytics access tokens. |
| The workbook showed App Service startup entries labeled `Error`. We inspected the surrounding console logs and correlated the database failure with PostgreSQL logs. | OpenSSL `rehash` warned about two duplicate certificates and a multi-certificate CA bundle. Certificate setup finished successfully. Separately, the first EF Core startup queried `__EFMigrationsHistory` before it existed, then created it and applied the initial migration. | In the workbook, exclude the three exact certificate warning messages and show rows with warning or error severity or failure text. This hides routine startup messages and still surfaces failures logged as informational. The deployed query hid all 18 known certificate warnings in the sampled logs and retained the EF Core failure. Keep other TLS errors visible and verify filters against live examples. |
| GitHub rejected required environment reviewers on the current repository plan. | The workflow uses the reviewed plan hash as its release gate. The GitHub deployment identity has Contributor access across the shared resource group. | Keep the exact plan-hash check. Use a dedicated resource group to narrow access when expanding this pattern, and add an enforced independent approval control if required. |

### November 24, 2026 release verification

The [Products release](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45288919876) succeeded for commit `e3fccca`. After the API was published, `/health` confirmed it could query PostgreSQL. The Azure OIDC refresh succeeded, and all three deployed workbook queries returned fresh data on attempt 11. The queries returned one API requests and failures row, three PostgreSQL CPU, memory, and storage rows, and one PostgreSQL active and failed connections row. See the [verification logs](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45288919876/job/138092355186).

The automatic Azure what-if for README-only commit `8520d24` reported all 23 resources unchanged, so we skipped redeployment. A live `/health` check returned `200 Healthy`, confirming that the API could query PostgreSQL. The deployed workbook queries passed on attempt 15 with fresh API request, PostgreSQL capacity, and PostgreSQL connection telemetry. See the [Azure what-if log](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45292280749/job/138103779525).

### November 24, 2026 `/version` release

The requirements agent set the acceptance checklist before implementation. The .NET agent implemented `GET /version`, and a separate test agent verified the one-field JSON response, the `"unknown"` fallback, and that the endpoint responds during a PostgreSQL outage. The primary agent checked that the package used the full checkout SHA, and the requirements agent independently reviewed the diff and test results. The primary agent merged after CI and automatic Codex review passed. [PR #2](https://github.com/SoucianceEqdamRashti/validateagents/pull/2) · [CI](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45438369019) · [Codex review](https://github.com/SoucianceEqdamRashti/validateagents/pull/2#issuecomment-7137835584)

The automatic Azure what-if reported 23 unchanged resources. The primary agent presented the commit, plan hash, and resource counts in chat and paused for explicit approval. The Azure infrastructure agent then ran the existing release workflow, which recomputed and matched the approved hash and reconciled all 23 resources. [Azure what-if](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45439022956) · [Deployment](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45449842934)

Live `/version` returned HTTP 200 with only `commitSha` set to `084a714faee73eab3b5683b996c0ce577b7f7ebf`. Live `/health` returned `200 Healthy`, confirming PostgreSQL connectivity. The deployed workbook returned 2 fresh API request rows, 3 PostgreSQL capacity rows, and 1 PostgreSQL connection row. The requirements agent verified the release evidence against the checklist. [Live verification logs](https://github.com/SoucianceEqdamRashti/validateagents/actions/runs/45449842934/job/138643577106)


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
