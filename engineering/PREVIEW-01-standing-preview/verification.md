# PREVIEW-01 verification

The required [Main CI gate](../../.github/workflows/ci.yml) includes [container verification](../../.github/workflows/container-preview.yml) for every PR and merged revision on `main`.

## Formal models

The workflow uses executable checks of the candidate revision, Docker network and PostgreSQL migration history.

## Invariants

- The tested commit and its PR parents match the GitHub event.
- The API and database use run-owned credentials, data and containers. The API listens on runner loopback.
- Only the post-merge live release may deploy to Azure.

## Requirement traceability

| Requirement | Verification |
| --- | --- |
| `PREVIEW-01-FEATURE` | Exact API revision and migration history, health, anonymous rejection, and the [smoke case](acceptance.json) plus changed feature acceptance manifests. |
| `PREVIEW-01-MIGRATION` | Fresh candidate SQL and base-to-candidate SQL on separate PostgreSQL databases when migrations change. Feature integration cases verify historical row preservation. |
| `PREVIEW-01-DELIVERY` | The runner owns both containers and launches them without Azure credentials. Live release verifies successful Main CI, a merged PR, exact current main, package digest and the existing live target. |
| `PREVIEW-01-TEST-DATA` | `PostgreSqlRespawnTests` against a real PostgreSQL Testcontainer. |

## Verification commands

- Run [Main CI](../../.github/workflows/ci.yml) and review the container job summary and `container-preview-results-attempt-<n>` artifact.
- Run `dotnet test Products.slnx --configuration Release` for the PostgreSQL integration suite.
- Run the repository governance workflow for the PowerShell acceptance selection and validation tests.

## Known limitations

The container checks verify application behavior and database migration mechanics. The live release verifies the existing target, publishes the tested package and checks live health and telemetry. A separate reviewed Azure plan governs infrastructure changes.
