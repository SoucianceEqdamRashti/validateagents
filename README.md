# Products API

Products API is a demo catalog where clients can create, look up, and update products. It shows how an ASP.NET Core service stores data in PostgreSQL, protects updates when two callers edit the same product, and checks its behavior before release to Azure.

[![Main CI](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml/badge.svg?branch=main&event=push)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml)
[![Bicep documentation](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml/badge.svg)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml)
[![API line coverage](https://github.com/SoucianceEqdamRashti/validateagents/blob/coverage-badge/badge_linecoverage.svg?raw=true)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml?query=branch%3Amain)

- **Understand the system.** See the [interactive architecture diagrams](https://soucianceeqdamrashti.github.io/validateagents/), [Markdown diagrams](https://github.com/SoucianceEqdamRashti/validateagents/blob/architecture-docs/docs/architecture/README.md), and [database schema](https://soucianceeqdamrashti.github.io/validateagents/database/).
- **Try it yourself.** [Run the API locally](#run-locally) and follow [a product update](#walkthrough-of-a-concurrent-product-update).
- **Review the evidence.** Find all five features in the [verification index](#feature-verification-index) and see how releases are approved in the [Azure release runbook](infra/README.md#release-sequence).

## Run locally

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

All Products routes require `X-API-Key`. For local development, obtain a key through your secret store and set `Authentication__ApiKey__KeyHashes__0` to the lowercase SHA-256 digest of its exact ASCII text before starting the app. Use successive indexes for additional keys. Set the HTTP client's private `apiKey` variable to the caller key when using the example requests. Health, version, and development OpenAPI remain anonymous. [AUTH-01](engineering/features/AUTH-01-api-key-authentication/requirements.md) · [Azure provisioning and rotation](infra/README.md#github-actions-release)

The initial migration creates the Products schema in PostgreSQL. Existing SQLite data requires a separate data transfer.

Run the integration tests with `dotnet test Products.slnx` while a Linux Docker daemon is reachable. The standard fixture starts one PostgreSQL 17 container per test assembly run and creates a fresh database for each case. Restart cases share the case database across API hosts. [PostgreSQL test fixture](Products.Api.Tests/Shared/Persistence/PostgreSqlAssemblyFixture.cs)

## Walkthrough of a concurrent product update

Two callers open the same product and edit it. PostgreSQL and the API work together to keep the second caller from overwriting the first caller's saved changes.

1. Use the example requests to create a product and read it by its returned ID. Both callers read the same version. The API sends a quoted `ETag`, an identifier for the version they read. [Example requests](Products.Api/Products.Api.http)
2. The first caller sends a PUT with the new name and price and copies that `ETag` into `If-Match`. The update returns `204 No Content`. PostgreSQL commits the product change and one event record in the outbox table in the same transaction. [Update transaction](Products.Api/Products/Update/UpdateProductEndpoint.cs#L73) · [Outbox table](https://soucianceeqdamrashti.github.io/validateagents/database/tables/ProductUpdateOutbox.html)
3. The second caller submits a PUT with the same original `If-Match` value. The API responds with `412 Precondition Failed` and leaves the saved product and outbox unchanged. To try it locally, send the update twice with the original tag. Retrieve the latest product and its new tag before deciding what to resubmit.
4. The integration test blocks two writes that use the same tag, then releases them. It checks that one wins and that only the winning update records an event. In the demo, events remain pending in PostgreSQL because startup registers no production event publisher. [Two-writer outbox test](Products.Api.Tests/Products/Update/ProductOutboxTests.cs#L169) · [Dispatcher startup check](Products.Api/Products/Publish/ProductUpdateDispatcher.cs#L20)

A validated PUT targeting a missing product returns `404`. An existing product requires `If-Match` or the API returns `428`. Invalid input, a malformed header, or a wildcard returns `400`. A valid list needs at least one strong match. If the version changes before the write or none of the supplied tags match, the API returns `412`. A successful PUT consumes the version, even if the submitted values are identical.

## Feature verification index

Main CI executes the .NET suite and checks the AUTH-01 formal model and generated case design. The feature reviews record the scope and outcomes of local model checking and mutation campaigns. Release acceptance has separate gates and is tracked in those reviews and the [Azure release runbook](infra/README.md#release-sequence).

| Feature | What runs in Main CI | Recorded local evidence and open scope |
| --- | --- | --- |
| [Create a product (PROD-01)](engineering/features/PROD-01-create-product/requirements.md) | Input validation, durable creation, and request diagnostics | Regression and affected-code mutation passed. Hosted release acceptance is pending. [Create review](engineering/features/PROD-01-create-product/pr-summary.md) |
| [Read a product (PROD-02)](engineering/features/PROD-02-get-product/requirements.md) | Lookup, missing products, ETags, and reads after restart | Regression and the shared ETag mutation check passed. Hosted release acceptance is pending. [Read review](engineering/features/PROD-02-get-product/pr-summary.md) |
| [Update a product (PROD-03)](engineering/features/PROD-03-update-product/requirements.md) | Conditional HTTP behavior, generated ETag cases, and competing writes | The bounded model, model mutation, and implementation mutation checks passed in their recorded scopes. Dependency and release acceptance remain pending. [Update review](engineering/features/PROD-03-update-product/pr-summary.md) |
| [Authenticate requests (AUTH-01)](engineering/features/AUTH-01-api-key-authentication/requirements.md) | TLC model checking, generated design verification, and authentication tests covering scenarios, generated inputs, and credential combinations | Recorded model and implementation mutation checks passed. The review tracks remaining hosted and live acceptance. [Authentication review](engineering/features/AUTH-01-api-key-authentication/pr-summary.md) |
| [Record and dispatch update events (PROD-04)](engineering/features/PROD-04-reliable-product-update-event-publication/requirements.md) | Atomic outbox writes, worker retry, and recovery across restarts with a controlled publisher | The bounded model, model mutation, and implementation mutation checks passed. Live delivery and trace retention remain open. [Outbox review](engineering/features/PROD-04-reliable-product-update-event-publication/pr-summary.md) |

## Continuous integration

Main CI checks local file links and section anchors in Markdown before building. Broken links fail the job, and the check runs offline.

[Main CI](.github/workflows/ci.yml) runs on pull requests targeting `main`, on pushes to `main`, and on manual dispatch. It restores, builds, and tests the API using PostgreSQL Testcontainers. After those checks pass, it restores, lints, and compiles Bicep, validates the checked-in snapshot, and runs the mocked stack workflow tests. The dedicated [Bicep documentation workflow](.github/workflows/bicep-docs.yml) checks the generated Markdown and HTML for freshness. The snapshot uses a synthetic Azure context.

Open the Main CI run's **Summary** in GitHub Actions to see API line and branch coverage and the class breakdown. The same run retains the full HTML report as the `api-coverage-html` artifact.

The application check also reports one result per AUTH-01 scenario. The `auth-01-tlc-log` and `auth-01-trx-report` artifacts retain the available TLC log and .NET test report. [AUTH-01 verification commands and final results](engineering/features/AUTH-01-api-key-authentication/verification/README.md)

The API badge shows line coverage from the latest successful `main` run that published to the `coverage-badge` branch.

## Generated files

A clone includes the application, tests, model sources, final feature evidence, and the offline outbox visualization. The [verification guide](engineering/verification/README.md) gives the commands to reproduce the checks.

Build outputs go under `bin/` and `obj/`, native test output under `TestResults/`, and generated coverage reports, local previews, and diagram exports under `artifacts/`. These outputs are ignored and can be recreated. The architecture and schema site is generated from the checked-in model and database migrations.

## Azure release

Every push to `main` runs an Azure what-if through the [release workflow](.github/workflows/release.yml). Review the plan artifact and copy the plan hash and full commit SHA from the run summary. To approve deployment, manually run **Release Products to Azure** on `main` with both values. The workflow checks the commit SHA and compares the approved hash with a fresh Azure preview before deploying. An approved release tests and publishes the API, then verifies that `/health` can query PostgreSQL and `/version` reports the approved commit.

After readiness passes, the workflow sends a read-only Products API request and runs the deployed Azure Monitor workbook's API request, PostgreSQL capacity, and PostgreSQL connection queries. Each query uses the workbook's Log Analytics workspace and a time range starting just before the probe. The verifier retries empty panes every 30 seconds for up to 30 attempts. If a pane stays empty, the verification step fails and names the missing signals. See the [infrastructure setup](infra/README.md) for release configuration and the workbook.
