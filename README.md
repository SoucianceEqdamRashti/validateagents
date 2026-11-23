# Products API

[![Main CI](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml/badge.svg?branch=main&event=push)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml)
[![Bicep documentation](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml/badge.svg)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/bicep-docs.yml)
[![API line coverage](https://github.com/SoucianceEqdamRashti/validateagents/blob/coverage-badge/badge_linecoverage.svg?raw=true)](https://github.com/SoucianceEqdamRashti/validateagents/actions/workflows/ci.yml?query=branch%3Amain)

Run from this directory with a .NET SDK that supports targeting .NET 10 and the ASP.NET Core 10 runtime. Set the `ConnectionStrings__Products` environment variable to a PostgreSQL connection string before starting the API. The configured database user needs permission to apply EF Core migrations at startup.

```powershell
dotnet run --project Products.Api
```

The development server listens at http://localhost:5090. The requests in [Products.Api.http](Products.Api/Products.Api.http) exercise both endpoints and the OpenAPI document.

| Method and route | Behavior |
| --- | --- |
| `POST /api/products` | Accepts a JSON body with `name` and `price`. Returns `201 Created` with the product and its `Location`. Invalid input returns `400 Bad Request`. |
| `GET /api/products/{id}` | Returns the product with `200 OK` or returns `404 Not Found`. |
| `GET /health` | Returns `200 OK` when the application can query PostgreSQL, or `503 Service Unavailable` when the database check fails. |

Names must contain 1–200 characters and cannot be blank. The API trims surrounding whitespace before saving. Prices are nonnegative decimals. Each product receives an integer ID.

The initial migration creates the Products schema in PostgreSQL. Existing SQLite data requires a separate data transfer.

Run the integration tests with `dotnet test Products.slnx` while a Linux Docker daemon is reachable. Each test starts and disposes its own PostgreSQL 17 container. The restart test starts two API hosts against the same container and checks that the initial migration was applied.

## Continuous integration

[Main CI](.github/workflows/ci.yml) runs on every push to `main` and supports manual runs. It restores, builds, and tests the API using PostgreSQL Testcontainers. After those checks pass, it restores, lints, and compiles Bicep, validates the checked-in snapshot, runs the mocked stack workflow tests, and checks the generated Markdown and HTML for freshness. The snapshot uses a synthetic Azure context.

Open the Main CI run's **Summary** in GitHub Actions to see API line and branch coverage and the class breakdown. The same run retains the full HTML report as the `api-coverage-html` artifact.

The API badge shows line coverage from the latest successful `main` run that published to the `coverage-badge` branch.

## Azure release

The [release workflow](.github/workflows/release.yml) runs manually on `main`. It uses GitHub OIDC to preview or deploy the workload stack. An approved release also tests and publishes the API, then calls the PostgreSQL-backed health endpoint. See the [infrastructure setup](infra/README.md) for release configuration and the Azure Monitor workbook.
