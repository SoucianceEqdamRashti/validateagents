# PROD-09 verification

The [requirements](requirements.md) and [repository coverage policy](../../coverage-policy.yaml) govern the feature. Key ownership, atomicity and rollback use the critical profile.

## Shared Codex workflow

The requirements specialist assessed immediate creation as Ready before implementation. Review PostgreSQL's role as shared state owner, the atomic boundary between receipt and product, and admission for an existing receipt when the approval policy changes. Record the frozen requirements, exact commands, applicable coverage obligations, results and independent findings in the seven-heading PR description and review. Use the existing native verification commands and retain reports with their source revision, policy and execution inputs.

[Shared PR review template](https://github.com/SoucianceEqdamRashti/codex-local-config/blob/main/skills/pr-review/SKILL.md) · [Local verification workflow](../verification/README.md)

## Formal models

The bounded literate model checks successful commit, same-key competition, rejected requests, replay and rollback. Its abstract actions map to PostgreSQL cases with controlled transaction schedules. HTTP parsing, authentication, diagnostics and schema compatibility require tests at their respective boundaries. Retain the checked model bounds, counterexamples or replay mappings, and critical model mutation results.

[Literate model](models/idempotent-create/specification.md) · [Native verification plan](models/idempotent-create/verification-plan.json) · [Model mutation plan](models/idempotent-create/mutation-plan.json)

## Invariants

- Unauthorized and invalid requests leave protected state unchanged.
- Each key identifies at most one committed creation. The product and receipt commit together, and abort leaves both absent.
- Matching replay returns the original receipt. Conflicting input leaves the committed product and receipt unchanged.
- An approval-covered miss creates no receipt, and a policy change cannot prevent replay of a committed receipt.

Under the model's weak fairness and database availability assumptions, submitted requests eventually settle.

## Requirement traceability

| Requirement | Required observation |
| --- | --- |
| PROD-09-AUTH, PROD-09-VALIDATE | Unauthorized calls are challenged before protected access. Invalid input returns `400`. A later valid request can use an unclaimed key. |
| PROD-09-COMMIT, PROD-09-REPLAY | Matching requests sharing a key return the same creation. Observe one durable product and receipt, then verify replay across restart, update and deletion. Distinct keys permit independent creations. |
| PROD-09-APPROVAL | A covered miss leaves products, receipts and submissions untouched. On a hit, a changed approval policy cannot prevent replay. |
| PROD-09-CONFLICT | Two immediate-create contenders with different normalized payloads racing for the same key produce one creation and one conflict. Inspect the receipt and winning product independently. |
| PROD-09-RECOVERY | Induce a fault before commit and observe no persisted product or receipt from that attempt. Retry the original request after the fault. Reuse a committed key after discarding its first response. |
| PROD-09-COMPATIBILITY, PROD-09-DIAGNOSTICS | Exercise the inherited unkeyed create, approval and CRUD flows and nonempty upgrade. Check that the creation diagnostic appears once and excludes the key and request data. |

## Verification commands

- Run the existing native TLC and formal mutation entry points with the pinned checker and the linked plans under [Formal models](#formal-models).
- Run `dotnet test Products.Api.Tests --filter 'FullyQualifiedName~ProductIdempotentCreationTests'` with Docker available. The cases use the existing PostgreSQL assembly fixture, a database per case, independent connections and explicit contention barriers with a real-time watchdog. Run the [standard solution checks](../verification/README.md#run-the-standard-checks) for inherited regressions.
- Run stock Stryker 5.2.0 with the [existing combined scope](../PROD-07-bulk-product-update/stryker.json). Use the [local qualification procedure](../verification/README.md#qualify-an-affected-scope) or the ready-event Main CI workflow. Preserve the 95% threshold, the native results and designated critical mutation attribution.

## Migration and deployed acceptance

Upgrade from `20261211132733_AddProductApprovalWorkflow` to `20261214123844_AddProductCreationReceipts`. The new receipt table needs no backfill and has no foreign key to products because receipts survive deletion. Rehearse the fresh and upgrade paths against PostgreSQL. Older binaries can read and write the additive schema, but serving one after keyed creation goes live suspends retry protection. Prefer forward repair once clients use keys.

Before PR review, Main CI must verify the exact candidate package and migration using [container verification](../../.github/workflows/container-preview.yml). The [feature smoke cases](acceptance.json) exercise a keyed create, matching replay, changed-payload conflict and anonymous rejection. Local and CI PostgreSQL tests additionally inspect durable counts and controlled failure and concurrency schedules.

After maintainer merge, use the [Azure release workflow and runbook](../../infra/README.md#release-sequence) to verify the exact merged commit and deployed database health. Direct feature verification then uses an uncovered synthetic fixture and a fresh key with an authorized caller on the verified endpoint. Observe `201` with the original product and location on matching replay, `409` on a valid changed payload, and `401` without credentials. Verify the fixture still has the original contents and remove it through the ordinary conditional DELETE. The receipt is retained by design. Record the release run and probe outcomes without recording the key or credentials. This post-merge check is pending at draft review.

## Known limitations

The bounded model abstracts PostgreSQL lock acquisition, HTTP parsing and receipt storage. The integration suite provides direct observations at those boundaries. Each successful keyed create adds a durable receipt that remains after product deletion. The approved feature scope excludes receipt expiration.
