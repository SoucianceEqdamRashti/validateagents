# PROD-08 product approval transaction

## Purpose, scope and boundaries

PostgreSQL serializes writes against the governed product row. This model checks the activation boundary when decisions, revisions, deletion and covered bulk writes compete. Native TLA+ uses the existing finite TLC runner to check both safety and restart liveness.

## Requirement and property intent traceability

The [native verification plan](verification-plan.json) maps requirements and property intents to checked operators. The [mutation plan](mutation-plan.json) identifies risk-bearing decisions and their corresponding detectors.

| Requirement | Property intent | Checked operator |
| --- | --- | --- |
| `PROD-08-SUBMIT`, `PROD-08-PUBLICATION` | `PROD-08-SUBMIT-PI1`, `PROD-08-PUBLICATION-PI1` | `RecoveryKeepsDurable` |
| `PROD-08-AUTHORIZATION`, `PROD-08-SUBMIT` | `PROD-08-AUTHORIZATION-PI1`, `PROD-08-SUBMIT-PI1` | `DecisionAuthorization` |
| `PROD-08-CONFLICT` | `PROD-08-CONFLICT-PI2` | `DecisionsPrecedeDeletion` |
| `PROD-08-CONFLICT`, `PROD-08-ATOMIC` | `PROD-08-CONFLICT-PI1`, `PROD-08-ATOMIC-PI1`, `PROD-08-ATOMIC-PI2` | `UniqueDecisions` |
| `PROD-08-CONFLICT`, `PROD-08-REVISE` | `PROD-08-CONFLICT-PI1`, `PROD-08-REVISE-PI1` | `ExactDecisionTarget` |
| `PROD-08-SUBMIT`, `PROD-08-REVISE` | `PROD-08-SUBMIT-PI1`, `PROD-08-REVISE-PI1` | `ImmutableSubmissions` |
| `PROD-08-REVISE`, `PROD-08-REJECT` | `PROD-08-REVISE-PI1`, `PROD-08-REJECT-PI1` | `DecisionHistory` |
| `PROD-08-REVISE`, `PROD-08-CONFLICT` | `PROD-08-REVISE-PI1`, `PROD-08-CONFLICT-PI1` | `OnePendingRevision` |
| `PROD-08-VISIBILITY`, `PROD-08-ATOMIC`, `PROD-08-REJECT`, `PROD-08-ELIGIBILITY` | `PROD-08-VISIBILITY-PI1`, `PROD-08-ATOMIC-PI1`, `PROD-08-REJECT-PI1`, `PROD-08-ELIGIBILITY-PI1`, `PROD-08-ATOMIC-PI2` | `CatalogueMatchesApprovals` |
| `PROD-08-ATOMIC`, `PROD-08-REJECT`, `PROD-08-PUBLICATION` | `PROD-08-ATOMIC-PI1`, `PROD-08-REJECT-PI1`, `PROD-08-PUBLICATION-PI1`, `PROD-08-ATOMIC-PI2` | `ExactEvents` |
| `PROD-08-BULK` | `PROD-08-BULK-PI1` | `CoveredBulkAtomicity` |
| `PROD-08-SUBMIT` | `PROD-08-SUBMIT-PI2` | `EventuallyOnline` |

## Actors and state ownership

A named maker can submit. One other identity can both submit and decide, so a valid approver key can exercise the self-approval path. An unnamed actor cannot submit or decide. PostgreSQL owns the governed product version and snapshot, submission sequence, statuses, decision history, and durable events. The application owns the online state. An independent request receipt list remembers the exact admitted proposal values. A restart observation records the independent pre-stop durable view. Both represent test observations rather than additional application persistence.

## State and initialization

The governed product starts with version 1. Its public values are either the prior catalogue snapshot or absent for a reserved identity. The hidden branch starts with its initial pending create submission, equivalent to the committed response from the create operation. The ordinary peer starts at version 1. No decisions or approval events have committed.

## Actions, guards and transitions

| Action | Guard and effect |
| --- | --- |
| Submit | An authorized maker stages an immutable snapshot at the current product version. The old pending revision becomes superseded. |
| Approve | An authorized distinct reviewer chooses the latest pending revision at its current base version and commits its exact snapshot, decision and event together. |
| Reject | An authorized reviewer chooses the latest pending revision at its current base version and commits its decision while preserving the previous active snapshot and events. |
| Roll back | A valid approval can fail before commit and leave all durable facts unchanged. |
| Delete | An active product disappears and the outstanding pending revision becomes ineligible. Prior decisions and events remain. |
| Ordinary write | An immediate write observes a governed row and leaves the catalogue unchanged. |
| Bulk attempt | One batch targets the governed and ordinary products. The governed target prevents the entire write. |
| Restart and recover | Service activity pauses. The independent durable observation must survive startup. |

## Atomicity boundaries

Each action stands for the linearization point of the corresponding transaction. A delete also supplies its independently observed ETag version, so an earlier tag cannot delete a product after an intervening activation. A request can still target an old revision because each decision selects a concrete submission from the finite history. TLC enumerates submission-before-decision and decision-before-submission orderings, decision competition, retries, and deletion races. Database lock waiting, rollback timing, and transaction implementation require controlled PostgreSQL tests.

## Safety invariants

An immutable submission invariant compares durable proposed snapshots against independent admission receipts. The audit captures the accepted revision, current revision at commit, prior status, current base version, acting identity and whether the product existed. Independent predicates check that these observations permit exactly one decision. The visible catalogue snapshot and version are derived independently from the approval audit. The event oracle requires the matching snapshot and version with exactly one event per recorded approval. Hidden submissions do not alter visibility. An independent peer version detects a partial bulk write even when the governed row stays unchanged.

## Liveness properties

If the service goes offline, it eventually recovers. Recovery does not imply a reviewer eventually acts. Pending work may remain pending indefinitely while reviewers are idle.

## Fairness assumptions

Weak fairness of the recovery action excludes a permanently halted environment that continues to permit recovery. The checker assesses deadlocks with idle behavior allowed while online. While offline, recovery is the only enabled action. A separate invariant compares durable observations during the offline interval. The model does not infer a maximum recovery latency.

## Failure and recovery

A failure before commit has no durable effects. Repeating a terminal decision has no update or event effect. Committed outbox records survive restart. Confirmation, retry and delivery behavior remain under [PROD-04](../../../PROD-04-reliable-product-update-event-publication/requirements.md).

## Concurrency scenarios

Bounded histories exercise concurrent replacement versus decision against the old revision, approval versus rejection, repeat approval, deletion versus approval, and a covered batch with an ordinary peer. The shared row serializes all relevant actions. Deletion applies to active products and leaves submission history available to the authorized workflow.

## Abstractions and bounds

There is one governed product, one ordinary peer, at most two submitted revisions, and two distinguishable submitted payloads. Actors represent a maker-only principal, a principal with both decision and submit permissions, and a caller without workflow authorization. The bounds permit a superseded and a newer revision or a rejected and revised submission, plus multiple successive approvals. A product version is a small positive integer. Incidental audit timestamp values, rejection text, API-key resolution, policy matching, row lock SQL, product identifier allocation, and event publishing are verified outside this model.

## Implementation observables

The HTTP product representation and ETag are the public observables. Authorized approval status reads observe revision identity and disposition. Independent PostgreSQL sessions can observe product version, decision identity, decision time, payload, rejection reason and queued events around a transaction. Counterexamples map to those observables rather than to the model's internal sequence indexes.

## Known limitations

The governed product enters this specification once an operator policy or persisted eligibility governs it. Direct matching, policy configuration, changes to operator policy, migrations, credential rotation and HTTP responses are implementation checks. The model assumes atomic PostgreSQL transactions, serialization via one product row for applicable writes, and reserved identifiers that are never reused. It does not model lock acquisition for general bulk requests, which remain under [PROD-07](../../../PROD-07-bulk-product-update/requirements.md).

## Executable formal source

~~~tla ProductApproval.tla =
---- MODULE ProductApproval ----
EXTENDS Naturals, Sequences, FiniteSets

Makers == {"maker", "reviewer"}
Actors == Makers \cup {"unnamed"}
Snapshots == {1, 2}
NoSnapshot == 0
PriorSnapshot == 3
RevisionLimit == 2

VARIABLES initialSnapshot, exists, snapshot, version, submissions, statuses,
          decisions, events, peerVersion, online, atRestart, receipts

product == <<exists, snapshot, version>>
approval == <<submissions, statuses, decisions>>
durable == <<product, approval, events, peerVersion>>
vars == <<initialSnapshot, durable, online, atRestart, receipts>>
latest == Len(submissions)
revisions == 1..latest
PublicSnapshot == IF exists THEN snapshot ELSE NoSnapshot

Submission(maker, data) == [maker |-> maker, data |-> data, base |-> version]
Decision(r, actor, outcome) ==
    [revision |-> r, actor |-> actor, outcome |-> outcome, latest |-> latest,
     prior |-> statuses[r], present |-> exists, base |-> version,
     submitted |-> submissions[r]]

Init ==
    /\ initialSnapshot \in {NoSnapshot, PriorSnapshot}
    /\ exists = TRUE
    /\ version = 1
    /\ IF initialSnapshot = NoSnapshot
       THEN /\ submissions \in {<<Submission(m, d)>> : m \in Makers, d \in Snapshots}
            /\ statuses = <<"pending">>
       ELSE /\ submissions = <<>>
            /\ statuses = <<>>
    /\ receipts = submissions
    /\ snapshot = initialSnapshot
    /\ decisions = <<>>
    /\ events = <<>>
    /\ peerVersion = 1
    /\ online = TRUE
    /\ atRestart = {}

SupersedePending ==
    IF latest > 0 /\ statuses[latest] = "pending"
    THEN [statuses EXCEPT ![latest] = "superseded"]
    ELSE statuses

Submit(maker, data) ==
    /\ online /\ exists
    /\ maker \in Makers
    /\ latest < RevisionLimit
    /\ submissions' = Append(submissions, Submission(maker, data))
    /\ receipts' = Append(receipts, Submission(maker, data))
    /\ statuses' = Append(SupersedePending, "pending")
    /\ UNCHANGED <<initialSnapshot, product, decisions, events, peerVersion, online, atRestart>>

PendingTarget(r) ==
    /\ exists /\ r = latest /\ statuses[r] = "pending"
    /\ submissions[r].base = version

CanApprove(r, actor) ==
    /\ PendingTarget(r)
    /\ actor = "reviewer" /\ actor # submissions[r].maker

Approve(r, actor) ==
    /\ online
    /\ CanApprove(r, actor)
    /\ decisions' = Append(decisions, Decision(r, actor, "approved"))
    /\ statuses' = [statuses EXCEPT ![r] = "approved"]
    /\ snapshot' = submissions[r].data
    /\ version' = version + 1
    /\ events' = Append(events, <<r, snapshot', version'>>)
    /\ UNCHANGED <<initialSnapshot, exists, submissions, peerVersion, online, atRestart, receipts>>

Reject(r, actor) ==
    /\ online
    /\ PendingTarget(r)
    /\ actor = "reviewer"
    /\ decisions' = Append(decisions, Decision(r, actor, "rejected"))
    /\ statuses' = [statuses EXCEPT ![r] = "rejected"]
    /\ UNCHANGED <<initialSnapshot, product, submissions, events, peerVersion, online, atRestart, receipts>>

RollBack(r, actor) ==
    /\ online
    /\ CanApprove(r, actor)
    /\ UNCHANGED vars \* failed transaction

Delete(expected) ==
    /\ online /\ exists /\ PublicSnapshot # NoSnapshot
    /\ version = expected
    /\ exists' = FALSE
    /\ statuses' = IF latest > 0 /\ statuses[latest] = "pending"
                   THEN [statuses EXCEPT ![latest] = "deleted"] ELSE statuses
    /\ UNCHANGED <<initialSnapshot, snapshot, version, submissions, decisions, events,
                   peerVersion, online, atRestart, receipts>>

MayWriteImmediately(targets) == \A p \in targets : p # "governed"

OrdinaryWrite(data) ==
    /\ online /\ exists /\ PublicSnapshot # NoSnapshot
    /\ IF MayWriteImmediately({"governed"})
       THEN /\ snapshot' = data
            /\ version' = version + 1
            /\ UNCHANGED <<initialSnapshot, exists, approval, events, peerVersion, online, atRestart, receipts>>
       ELSE UNCHANGED vars

BulkAttempt ==
    /\ online /\ exists /\ PublicSnapshot # NoSnapshot
    /\ IF MayWriteImmediately({"governed", "peer"})
       THEN /\ peerVersion' = peerVersion + 1
            /\ UNCHANGED <<initialSnapshot, product, approval, events, online, atRestart, receipts>>
       ELSE UNCHANGED vars

Restart ==
    /\ online
    /\ online' = FALSE
    /\ atRestart' = {durable}
    /\ UNCHANGED <<initialSnapshot, durable, receipts>>

Recover ==
    /\ ~online
    /\ online' = TRUE
    /\ atRestart' = {}
    /\ UNCHANGED <<initialSnapshot, durable, receipts>>

Next ==
    \/ \E m \in Actors, d \in Snapshots : Submit(m, d)
    \/ \E r \in revisions, a \in Actors : Approve(r, a) \/ Reject(r, a) \/ RollBack(r, a)
    \/ \E expected \in 1..(RevisionLimit + 1) : Delete(expected)
    \/ \E d \in Snapshots : OrdinaryWrite(d)
    \/ BulkAttempt \/ Restart \/ Recover

Spec == Init /\ [][Next]_vars /\ WF_vars(Recover)

DecisionIndexes == 1..Len(decisions)
ApprovalIndexes == {i \in DecisionIndexes : decisions[i].outcome = "approved"}
RevisionDecisions(r) == {i \in DecisionIndexes : decisions[i].revision = r}
SnapshotAfterApprovals ==
    IF ApprovalIndexes = {} THEN initialSnapshot
    ELSE LET i == CHOOSE j \in ApprovalIndexes : \A k \in ApprovalIndexes : k <= j
         IN decisions[i].submitted.data

RecoveryKeepsDurable == online \/ durable \in atRestart

DecisionAuthorization ==
    /\ \A r \in revisions : submissions[r].maker \in Makers
    /\ \A i \in DecisionIndexes :
        LET d == decisions[i] IN
            /\ d.actor = "reviewer"
            /\ d.outcome = "approved" => d.actor # d.submitted.maker

DecisionsPrecedeDeletion == \A i \in DecisionIndexes : decisions[i].present

UniqueDecisions == \A r \in revisions : Cardinality(RevisionDecisions(r)) <= 1

ExactDecisionTarget ==
    \A i \in DecisionIndexes :
        LET d == decisions[i] IN
            /\ d.revision = d.latest
            /\ d.prior = "pending"
            /\ d.base = d.submitted.base

ImmutableSubmissions == submissions = receipts

DecisionHistory ==
    \A i \in DecisionIndexes :
        LET d == decisions[i] IN
            /\ d.revision \in revisions
            /\ submissions[d.revision] = d.submitted
            /\ statuses[d.revision] = d.outcome

OnePendingRevision ==
    /\ Len(statuses) = latest
    /\ \A r \in revisions :
        IF RevisionDecisions(r) = {}
        THEN statuses[r] = IF r < latest THEN "superseded" ELSE IF exists THEN "pending" ELSE "deleted"
        ELSE statuses[r] \in {"approved", "rejected"}

CatalogueMatchesApprovals ==
    /\ snapshot = SnapshotAfterApprovals
    /\ PublicSnapshot = IF exists THEN SnapshotAfterApprovals ELSE NoSnapshot
    /\ version = 1 + Cardinality(ApprovalIndexes)

ExactEvents ==
    /\ Len(events) = Cardinality(ApprovalIndexes)
    /\ \A i \in ApprovalIndexes :
        LET ordinal == Cardinality({k \in ApprovalIndexes : k <= i})
            d == decisions[i]
        IN events[ordinal] = <<d.revision, d.submitted.data, d.base + 1>>

CoveredBulkAtomicity == peerVersion = 1

EventuallyOnline == ~online ~> online
====
~~~

~~~tlacfg ProductApproval.cfg =
SPECIFICATION Spec
INVARIANT RecoveryKeepsDurable
INVARIANT DecisionAuthorization
INVARIANT DecisionsPrecedeDeletion
INVARIANT UniqueDecisions
INVARIANT ExactDecisionTarget
INVARIANT ImmutableSubmissions
INVARIANT DecisionHistory
INVARIANT OnePendingRevision
INVARIANT CatalogueMatchesApprovals
INVARIANT ExactEvents
INVARIANT CoveredBulkAtomicity
PROPERTY EventuallyOnline
~~~

## Verification

Use the [native verification plan](verification-plan.json) with TLC 2.19 from the reviewed TLA+ Tools 1.7.4 jar. The checker explores the complete finite graph. TLC deadlock checking is enabled. See the [critical mutation plan](mutation-plan.json) for the controls on the verification properties.

Run the shared scripts from the checkout root in PowerShell 7.4 or later. Set `$skills` to the shared skills directory and `$tlcJar` to the pinned jar. Use fresh output directories for each experiment.

~~~powershell
$feature = 'engineering/PROD-08-product-approval-workflow'
$model = "$feature/models/product-approval"
$pin = '936a262061c914694dfd669a543be24573c45d5aa0ff20a8b96b23d01e050e88'
& "$skills/literate-specification/scripts/Test-LiterateModel.ps1" -ProjectRoot $PWD -Manifest "$model/manifest.json" -InputsOnly
& "$skills/tla-modeling/scripts/Invoke-TlaVerification.ps1" -ProjectRoot $PWD -Plan "$model/verification-plan.json" -Output 'TestResults/v/p8t' -Jar $tlcJar -JarSha256 $pin
& "$skills/model-mutation-testing/scripts/Invoke-ModelMutation.ps1" -ProjectRoot $PWD -Plan "$model/mutation-plan.json" -Output 'TestResults/v/p8m' -Jar $tlcJar -JarSha256 $pin
~~~
