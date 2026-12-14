# PROD-09 verification

The [requirements](requirements.md) and [repository coverage policy](../../coverage-policy.yaml) govern the feature. Key ownership, atomicity and rollback use the critical profile.

## Shared Codex workflow

The requirements specialist assessed immediate creation as Ready before implementation. Review PostgreSQL's role as shared state owner, the atomic boundary between receipt and product, and admission for an existing receipt when the approval policy changes. Record the frozen requirements, exact commands, applicable coverage obligations, results and independent findings in the seven-heading PR description and review. Use the existing native verification commands and retain reports with their source revision, policy and execution inputs.

The bounded literate model checks successful commit, same-key competition, rejected requests, replay and rollback. Its abstract actions map to PostgreSQL cases with controlled transaction schedules. HTTP parsing, authentication, diagnostics and schema compatibility require tests at their respective boundaries. Retain the checked model bounds, counterexamples or replay mappings, and critical model mutation results.

[Literate model](models/idempotent-create/specification.md) · [Native verification plan](models/idempotent-create/verification-plan.json) · [Model mutation plan](models/idempotent-create/mutation-plan.json)

[Shared PR review template](https://github.com/SoucianceEqdamRashti/codex-local-config/blob/main/skills/pr-review/SKILL.md) · [Local verification workflow](../verification/README.md)

## Evidence by requirement

| Requirement | Required observation |
| --- | --- |
| PROD-09-AUTH, PROD-09-VALIDATE | Unauthorized calls are challenged before protected access. Invalid input returns `400`. A later valid request can use an unclaimed key. |
| PROD-09-COMMIT, PROD-09-REPLAY | Matching requests sharing a key return the same creation. Observe one durable product and receipt, then verify replay across restart, update and deletion. Distinct keys permit independent creations. |
| PROD-09-APPROVAL | A covered miss leaves products, receipts and submissions untouched. On a hit, a changed approval policy cannot prevent replay. |
| PROD-09-CONFLICT | Different normalized payloads racing for the same key produce one creation and one conflict. Inspect the receipt and winning product independently. |
| PROD-09-RECOVERY | Induce a fault before commit and observe no persisted product or receipt from that attempt. Retry the original request after the fault. Reuse a committed key after discarding its first response. |
| PROD-09-COMPATIBILITY, PROD-09-DIAGNOSTICS | Exercise the inherited unkeyed create, approval and CRUD flows and nonempty upgrade. Check that the creation diagnostic appears once and excludes the key and request data. |

Use the existing PostgreSQL assembly fixture and a new database per test case. Use independent connections and explicit barriers for contention, with a real-time watchdog. Run the existing combined Stryker scope and preserve the critical 95% threshold and exact affected-code results. Draft Main CI runs fast verification and the container rehearsal. The ready-event workflow performs applicable merge qualification.

## Migration and deployed acceptance

Upgrade from `20261211132733_AddProductApprovalWorkflow` to `20261214123844_AddProductCreationReceipts`. The new receipt table needs no backfill and has no foreign key to products because receipts survive deletion. Rehearse the fresh and upgrade paths against PostgreSQL. Older binaries can read and write the additive schema, but serving one after keyed creation goes live suspends retry protection. Prefer forward repair once clients use keys.

Before PR review, Main CI must verify the exact candidate package and migration using [container verification](../../.github/workflows/container-preview.yml). The [feature smoke cases](acceptance.json) exercise a keyed create, matching replay, changed-payload conflict and anonymous rejection. Local and CI PostgreSQL tests additionally inspect durable counts and controlled failure and concurrency schedules.

After maintainer merge, use the [Azure release workflow and runbook](../../infra/README.md#release-sequence) to verify the exact merged commit and deployed database health. Direct feature verification then uses an uncovered synthetic fixture and a fresh key with an authorized caller on the verified endpoint. Observe `201` with the original product and location on matching replay, `409` on a valid changed payload, and `401` without credentials. Verify the fixture still has the original contents and remove it through the ordinary conditional DELETE. The receipt is retained by design. Record the release run and probe outcomes without recording the key or credentials. This post-merge check is pending at draft review.
