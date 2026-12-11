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

## Known limitations

Hosted execution uses the `main` workflow and its restricted environment. Draft CI runs the local checks. An exact hosted rehearsal of a changed trusted workflow follows its adoption to `main`. Respawn exercises the isolated test database. The hosted ordinary feature workflow uses run-owned fixtures and does not have a private reset runner.
