# PREVIEW-01 verification

## Formal models

Not selected. The assurance boundaries are the trusted workflow, the isolated database and the exact package and SQL inputs.

## Invariants

- Preview targets only the designated slot and its dedicated private PostgreSQL server.
- The package hash, PR head and `main` baseline match the admitted evidence before any slot write.
- Ordinary previews use their own product fixtures and verify the full migration history before accepting the exact API revision.
- The migration helper can manage only its own run-scoped resources. Delivery qualification cannot stand in for feature or migration evidence.

## Requirement traceability

| Requirement | Verification |
| --- | --- |
| `PREVIEW-01-FEATURE` | [Hosted smoke case](acceptance.json), `PreviewMigrationTests`, and the ordinary preview Pester cases |
| `PREVIEW-01-MIGRATION` | Migration Pester cases, exact base and candidate SQL evidence, and separate hosted migration results |
| `PREVIEW-01-DELIVERY` | `scripts/tests/test_hosted_preview.py` and the separate preview and delivery evidence |
| `PREVIEW-01-TEST-DATA` | `PostgreSqlRespawnTests` against the real PostgreSQL Testcontainer |

## Verification commands

- `dotnet test Products.slnx --configuration Release`
- `python -B -m unittest discover -s scripts/tests`
- Run Pester against `infra/tests` and `azure-stack-tool/tests` using the pinned Main CI invocation.

## Container preview pilot

The [container pilot workflow](../../.github/workflows/container-preview.yml) runs for same-repository draft PRs from branches prefixed `ci/pilot-runner-preview`. It tests the exact published API against a fresh PostgreSQL 17 container using the declared smoke case. The API checks its migration history at startup after the job applies the candidate SQL. The database is reachable on the Docker network and the API is bound to the runner loopback. GitHub retains the HTTP results and the run summary identifies the head, base and Docker execution time.

For the concurrency comparison, open a disposable draft while an authorized release from a separate merge is holding the Azure release lock. Record the two exact run links and compare the job start and completion times. Overlap demonstrates that an Azure release does not delay this container verification. GitHub runner availability can still affect job start time. The pilot has separate evidence and leaves the existing Azure feature and migration gates in place.

## Known limitations

Hosted execution uses the `main` workflow and its restricted environment. Draft CI runs the local checks. An exact hosted rehearsal of a changed trusted workflow follows its adoption to `main`. Respawn exercises the isolated test database. The hosted ordinary feature workflow uses run-owned fixtures and does not have a private reset runner.

<!-- Disposable runner-local overlap comparison. Do not merge this draft. -->
