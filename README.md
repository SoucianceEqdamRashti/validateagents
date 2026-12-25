# Products API

Products API is a demo catalog where clients can create, look up, update, and delete products. It shows how an ASP.NET Core service uses PostgreSQL to protect concurrent writes, record durable product events, and verify behavior before release to Azure.

[![Main CI](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml/badge.svg?branch=main&event=push)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml)
[![Bicep documentation](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml/badge.svg)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml)
[![API line coverage](https://github.com/SoucianceEqdamRashti/validateagents/blob/coverage-badge/badge_linecoverage.svg?raw=true)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml?query=branch%3Amain)

- **Understand the system.** See the [interactive architecture diagrams](https://soucianceeqdamrashti.github.io/validateagents/), [Markdown diagrams](https://github.com/SoucianceEqdamRashti/validateagents/blob/architecture-docs/docs/architecture/README.md), and [database schema](https://soucianceeqdamrashti.github.io/validateagents/database/).
- **Try it yourself.** [Run the API locally](#run-locally) and follow [a product update](#walkthrough-of-a-concurrent-product-update).
- **Review the evidence.** Find the [feature verification index](#feature-verification-index) and see how releases are approved in the [Azure release runbook](infra/README.md#release-sequence).
- **Follow the delivery workflow.** Read the [software delivery automation guide](https://soucianceeqdamrashti.github.io/validateagents/delivery-guide/).

## Run locally

Run from this directory with a .NET SDK that supports targeting .NET 10 and the ASP.NET Core 10 runtime. Set the `ConnectionStrings__Products` environment variable to a PostgreSQL connection string before starting the API. The configured database user needs permission to apply EF Core migrations at startup.

```powershell
dotnet run --project Products.Api
```

The development server listens at http://localhost:5090. See [Products.Api.http](Products.Api/Products.Api.http) for example requests.

| Method and route | Behavior |
| --- | --- |
| `POST /api/products` | Accepts `name` and `price`. Returns `201 Created` for an immediately active product or `202 Accepted` for a covered proposal. Immediate creation supports an optional `Idempotency-Key`. |
| `GET /api/products/{id}` | Returns the product and its current strong `ETag` with `200 OK` or returns `404 Not Found`. |
| `HEAD /api/products/{id}` | Returns `200 OK` with the strong `ETag` of the active version, `404 Not Found` if no active version exists, or `401 Unauthorized` without valid credentials. Each response has an empty body. |
| `PUT /api/products/{id}` | Requires an active product's current `If-Match`. Returns `204 No Content` for an immediate replacement or `202 Accepted` for a covered proposal. |
| `DELETE /api/products/{id}` | Removes the product when `If-Match` matches the current version. Returns `204 No Content` after the deletion and its outbox event commit. |
| `GET /health` | Returns `200 OK` when the application can query PostgreSQL, or `503 Service Unavailable` when the database check fails. |
| `GET /version` | Returns `200 OK` with JSON containing only `commitSha`. GitHub release packages report the full source commit SHA. Local builds without release metadata report `"unknown"`. This endpoint does not query PostgreSQL. |

Names must contain 1–200 characters and cannot be blank. The API trims surrounding whitespace before saving. Prices are nonnegative decimals. Each product receives an integer ID.

For immediate creation retries, send the same lowercase UUID v4 in `Idempotency-Key`. The same normalized input returns the original `201`, product and `Location`, even after the product is changed or deleted. Reusing the key with a different name or price returns `409`. Use a fresh key for a new creation. Approval submissions use the unkeyed flow. [Idempotent creation contract](engineering/PROD-09-idempotent-product-creation/requirements.md)

All Products routes require `X-API-Key`. For local development, obtain a key through your secret store and set `Authentication__ApiKey__KeyHashes__0` to the lowercase SHA-256 digest of its exact ASCII text before starting the app. Use successive indexes for additional keys. Set `PRODUCTS_API_KEY` to the caller key in the HTTP client's process environment before opening the client. Health, version, and development OpenAPI remain anonymous. [AUTH-01](engineering/AUTH-01-api-key-authentication/requirements.md) · [Azure provisioning and rotation](infra/README.md#github-actions-release)

The initial migration creates the Products schema in PostgreSQL. Existing SQLite data requires a separate data transfer.

Repository build and verification scripts use .NET and PowerShell. Run the full suite with `dotnet test Products.slnx` while a Linux Docker daemon is reachable. The `Execution=PostgreSql` trait selects Docker-dependent tests across `IntegrationTests/` and `PropertyTests/`. The shared fixture starts one PostgreSQL 17 container per test assembly run and creates a fresh database for each case. Restart cases share the case database across API hosts. [PostgreSQL test fixture](Products.Api.Tests/Support/Persistence/PostgreSqlAssemblyFixture.cs)

The architecture tests run from their own project without Docker. New production projects join the architecture tests through the solution and the repository's project and folder conventions. [Architecture tests](Products.Architecture.Tests/README.md)

## Product approvals

Operators configure existing product IDs with `Products__Approval__ProductIds__0` and catalogue name prefixes with `Products__Approval__NamePrefixes__0`. Use successive indexes for additional entries. The API checks both the current and proposed names, ignoring case. Once a product enters approval, it continues using the workflow. A bulk request containing a covered product fails as a whole.

Configure named API keys using `Authentication__ApiKey__Principals__0__Id`, `Authentication__ApiKey__Principals__0__KeyHashes__0` and, for an approver, `Authentication__ApiKey__Principals__0__CanApprove=true`. Use stable, distinct operator-assigned IDs and the same SHA-256 digest format as legacy keys. IDs are stored in lowercase. Rotate keys by adding a new digest under the same ID and removing the old digest after clients switch. Use different identities for submission and approval.

For Azure App Service, set a Custom connection string named `ProductApproval` on the intended app or slot and mark it as a deployment slot setting if you use slot swaps. Its JSON object has an `Eligibility` object with `ProductIds` and `NamePrefixes` arrays, and a `Principals` array with the named key configuration. This approval configuration takes precedence over the local approval settings and is separate from the app settings replaced by stack releases. Keep live credentials confined to the live app. [App Service configuration](https://learn.microsoft.com/en-us/azure/app-service/web-sites-configure)

A covered create or update returns `202 Accepted` and a `Location` ending in `/api/products/{id}/approvals/{submissionId}`. The submitter and approvers can GET that URL to see the exact values and current status. An approver can POST to `/approve` or to `/reject` with a JSON `reason` at that URL. The submitter can POST a replacement `name` and `price` to `/revisions` on their latest pending or rejected submission. A new revision has a new URL and supersedes any pending revision. A stale or already decided submission returns `409 Conflict` on a decision attempt.

Catalogue GET continues to serve the active product while an update is pending. A covered new product first becomes retrievable after approval. Enable coverage only after all serving instances run a workflow-compatible build with consistent policy settings. After staging starts, use a workflow-compatible build for recovery. [PROD-08 requirements](engineering/PROD-08-product-approval-workflow/requirements.md)

## Walkthrough of a concurrent product update

Two callers open the same product and edit it. PostgreSQL and the API work together to keep the second caller from overwriting the first caller's saved changes.

1. Use the example requests to create a product and read it by its returned ID. Both callers read the same version. The API sends a quoted `ETag`, an identifier for the version they read. [Example requests](Products.Api/Products.Api.http)
2. The first caller sends a PUT with the new name and price and copies that `ETag` into `If-Match`. The update returns `204 No Content`. PostgreSQL commits the product change and one event record in the outbox table in the same transaction. [Update transaction](Products.Api/Products/Update/UpdateProductEndpoint.cs#L73) · [Outbox table](https://soucianceeqdamrashti.github.io/validateagents/database/tables/ProductUpdateOutbox.html)
3. The second caller submits a PUT with the same original `If-Match` value. The API responds with `412 Precondition Failed` and leaves the saved product and outbox unchanged. To try it locally, send the update twice with the original tag. Retrieve the latest product and its new tag before deciding what to resubmit.
4. The integration test blocks two writes that use the same tag, then releases them. It checks that one wins and that only the winning update records an event. In the demo, events remain pending in PostgreSQL because startup registers no production event publisher. [Two-writer outbox test](Products.Api.Tests/IntegrationTests/Publish/ProductOutboxTests.cs#L169) · [Dispatcher startup check](Products.Api/Products/Publish/ProductUpdateDispatcher.cs#L20)

A validated PUT targeting a missing product returns `404`. An existing product requires `If-Match` or the API returns `428`. Invalid input, a malformed header, or a wildcard returns `400`. A valid list needs at least one strong match. If the version changes before the write or none of the supplied tags match, the API returns `412`. A successful PUT consumes the version, even if the submitted values are identical.

## Feature verification index

Each feature specifies how correctness is verified. Pull requests record changes and reviews, and GitHub Actions retains execution results.

| Feature | Verification |
| --- | --- |
| [Create a product (PROD-01)](engineering/PROD-01-create-product/requirements.md) | [Verification](engineering/PROD-01-create-product/verification.md) |
| [Read a product (PROD-02)](engineering/PROD-02-get-product/requirements.md) | [Verification](engineering/PROD-02-get-product/verification.md) |
| [Update a product (PROD-03)](engineering/PROD-03-update-product/requirements.md) | [Verification](engineering/PROD-03-update-product/verification.md) |
| [Authenticate requests (AUTH-01)](engineering/AUTH-01-api-key-authentication/requirements.md) | [Verification](engineering/AUTH-01-api-key-authentication/verification.md) |
| [Record and dispatch update events (PROD-04)](engineering/PROD-04-reliable-product-update-event-publication/requirements.md) | [Verification](engineering/PROD-04-reliable-product-update-event-publication/verification.md) |
| [Delete a product (PROD-05)](engineering/PROD-05-delete-product/requirements.md) | [Verification](engineering/PROD-05-delete-product/verification.md) |
| [Approve product changes (PROD-08)](engineering/PROD-08-product-approval-workflow/requirements.md) | [Verification](engineering/PROD-08-product-approval-workflow/verification.md) |
| [Retry product creation (PROD-09)](engineering/PROD-09-idempotent-product-creation/requirements.md) | [Verification](engineering/PROD-09-idempotent-product-creation/verification.md) |

## Continuous integration

Main CI checks local file links and section anchors in Markdown before building. Broken links fail the job, and the check runs offline.

[Main CI](.github/workflows/ci.yml) runs on pull requests targeting `main`, on pushes to `main`, and on manual dispatch. It restores, builds, and tests the API using PostgreSQL Testcontainers. After those checks pass, it restores, lints, and compiles Bicep, validates the checked-in snapshot, and runs the mocked stack workflow tests. The dedicated [Bicep documentation workflow](.github/workflows/bicep-docs.yml) checks the generated Markdown and HTML for freshness. The snapshot uses a synthetic Azure context.

Open the Main CI run's **Summary** in GitHub Actions to see API line and branch coverage and the class breakdown. The same run retains the full HTML report as the `api-coverage-html` artifact.

Main CI retains available reports even when a check fails. Download `api-verification` for the .NET TRX, raw coverage, documentation link check, and AUTH-01 model log, design coverage, and scenario summary. Download `infrastructure-test-results` for Pester NUnit XML and the PostgreSQL preview isolation log. The Architecture workflow publishes its model and project-reference check reports as `architecture-validation`. [AUTH-01 verification](engineering/AUTH-01-api-key-authentication/verification.md) · [Architecture workflow](.github/workflows/architecture.yml)

The API badge shows line coverage from the latest successful `main` run that published to the `coverage-badge` branch.

## Generated files

A clone includes the application, tests, model sources, living verification specifications, and the offline outbox visualization. The [verification guide](engineering/verification/README.md) gives the commands to reproduce the checks.

Build outputs go under `bin/` and `obj/`, native test output under `TestResults/`, and generated coverage reports, local previews, and diagram exports under `artifacts/`. These outputs are ignored and can be recreated. The architecture and schema site is generated from the checked-in model and database migrations.

## Azure release

Every push to `main` runs an Azure what-if through the [release workflow](.github/workflows/release.yml). Review the plan artifact and copy the plan hash and full commit SHA from the run summary. To approve deployment, manually run **Release Products to Azure** on `main` with both values. The workflow checks the commit SHA and compares the approved hash with a fresh Azure preview before deploying. An approved release tests and publishes the API, then verifies that `/health` can query PostgreSQL and `/version` reports the approved commit.

After readiness passes, the workflow sends a read-only Products API request and runs the deployed Azure Monitor workbook's API request, PostgreSQL capacity, and PostgreSQL connection queries. Each query uses the workbook's Log Analytics workspace and a time range starting just before the probe. The verifier retries empty panes every 30 seconds for up to 30 attempts. If a pane stays empty, the verification step fails and names the missing signals. See the [infrastructure setup](infra/README.md) for release configuration and the workbook.
