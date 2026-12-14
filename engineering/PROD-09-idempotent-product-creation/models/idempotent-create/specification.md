# PROD-09 keyed product creation transaction

## Purpose, scope and boundaries

The [requirements](../../requirements.md) and [verification specification](../../verification.md) govern keyed creation. Two request attempts compete for one or two idempotency keys. The model checks exclusion at the claim boundary, durable commit and abort, response selection, and receipt survival when the product or its eligibility changes. Native TLA+ lets the existing TLC runner check finite reachability and progress under weak fairness.

## Actors and state ownership

PostgreSQL owns the catalogue and receipts. A receipt stores the product ID and the original normalized payload. The model uses a request slot as the allocated product ID, with each slot consumed at most once. A retired-ID set records deletions so the oracle can still distinguish a never-created product from a deleted product. Clients supply keys and payloads and may issue a retry from the second request slot. The policy belongs to the operator. Recorded decisions are model observations of the receipt and policy at resolution and the returned status and body.

## State and initialization

The catalogue and receipts start empty and both request slots are idle. Approval coverage is initially off and the host is online.

## Actions, guards and transitions

| Action | Guard and effect |
| --- | --- |
| Submit | An unused slot starts waiting with a key, payload and caller class. |
| RejectInput | Anonymous or invalid input settles with the inherited response before accessing a receipt. |
| Admit | If a receipt exists, settle with its original representation or a conflict. If the key has no committed receipt and requires approval, refuse the operation even while an immediate contender is in flight. Otherwise a valid waiter waits for any existing claim on that key before claiming it. |
| Commit | A claimant writes the catalogue row and receipt in one transition. The client can observe the created response or lose it after commit. |
| Abort | A claimant releases the key with no durable changes. |
| ChangePolicy, Modify, Delete | An operator can alter whether payload 1 requires approval. An existing product's live payload can change or the product can be deleted. |
| Restart, Recover | One temporary host outage pauses request processing. Recovery preserves durable state. The request slots represent outstanding client work across the outage. |

## Atomicity boundaries

The claim is an abstraction of the per-key database serialization boundary. The owner proceeds to commit or abort. An immediate-eligible waiter observes the receipt after that outcome. An approval-covered miss may settle earlier because the transaction's receipt is uncommitted. An approval refusal consumes no key and creates no submission.

## Requirement and property intent traceability

| Requirement | Property intent | Checked property |
| --- | --- | --- |
| `PROD-09-AUTH` | `PROD-09-AUTH-PI1` | `AuthorizationIsolated` requires a challenge, no returned receipt, and no product side effect from an anonymous request. |
| `PROD-09-VALIDATE` | `PROD-09-VALIDATE-PI1` | `InvalidRequestsIsolated` requires validation failure with no claim or product. |
| `PROD-09-COMMIT` | `PROD-09-COMMIT-PI1` | `AtomicCommit` links every durable product to its exact receipt and permits at most one creation per key. A created response supplies the receipt. |
| `PROD-09-REPLAY` | `PROD-09-REPLAY-PI1` | `ExactReplay` returns the captured original receipt without creating again. |
| `PROD-09-CONFLICT` | `PROD-09-CONFLICT-PI1` | `ConflictIsReadOnly` requires `409` and an unchanged receipt when normalized inputs differ. |
| `PROD-09-APPROVAL` | `PROD-09-APPROVAL-PI1` | `ApprovalPrecedence` checks that applicable unused keys are refused and existing receipts govern replay even after coverage changes. |
| `PROD-09-RECOVERY` | `PROD-09-RECOVERY-PI1` | `AbortIsReadOnly` checks that an abort produces neither durable write. |
| `PROD-09-RECOVERY` | `PROD-09-RECOVERY-PI2` | `EverySubmittedAttemptSettles` checks that every submitted attempt eventually completes. |

## Safety invariants

The model represents the catalogued product and receipt independently and derives their expected pairing from original client input and allocated identifiers. Success without a receipt and duplicate creations are observable errors even after a later deletion. The response oracle uses the captured receipt and caller input independently of the status and body actually sent.

## Liveness properties

A submitted request eventually settles. Settlement includes rejection, replay, successful commit, commit with a lost response, or explicit abort.

## Fairness assumptions

Weak fairness of each slot's decision and completion actions and of recovery describes a responsive database and scheduler after the single outage. Callers need not submit a request. Idle behavior allows a finished or idle system to wait. The temporal check independently rules out permanent blockage after submission.

## Failure and recovery

An abort releases its claim without committing either write. A commit may succeed without delivering the response. A host restart preserves catalogued products and receipts, and a later attempt can replay the previous outcome.

## Concurrency scenarios

The two attempts can be distinct clients with the same or differing input, independent keys, a failure followed by another attempt, or one original request and one retry after catalogue modification, deletion or a policy change.

## Abstractions and bounds

The bounds are two request slots, two keys, two distinguishable normalized payloads, four caller or input classes, one outage and finite product identifiers. The model allows indefinite policy changes.

## Implementation observables

The POST response status, representation and Location and independent PostgreSQL observations of product, approval and receipt rows supply the implementation oracles.

## Known limitations

The model starts after routing. Credential resolution, UUID and payload parsing, response serialization, trace diagnostics, migrations and SQL locking are implementation obligations. Existing approval submission behavior for unkeyed calls remains under [PROD-08](../../../PROD-08-product-approval-workflow/requirements.md).

## Executable formal source

~~~tla ProductCreate.tla =
---- MODULE ProductCreate ----
EXTENDS Naturals, FiniteSets

Attempts == {1, 2}
Keys == {"a", "b"}
Payloads == {1, 2}
ValidKinds == {"named", "legacy"}
Kinds == ValidKinds \cup {"anonymous", "invalid"}
EmptyReceipt == <<0, 0>>
EmptyDecision == [status |-> "pending", body |-> EmptyReceipt,
                  prior |-> EmptyReceipt, covered |-> FALSE]

VARIABLES request, phase, catalogue, retired, receipt, decision, policy, host

durable == <<catalogue, retired, receipt>>
vars == <<request, phase, durable, decision, policy, host>>
Seen == {id \in Attempts : catalogue[id] # 0 \/ id \in retired}
Online == host # "offline"
Decision(status, body, prior, covered) ==
    [status |-> status, body |-> body, prior |-> prior, covered |-> covered]

Init ==
    /\ request = [id \in Attempts |-> [key |-> "a", data |-> 1, kind |-> "named"]]
    /\ phase = [id \in Attempts |-> "idle"]
    /\ catalogue = [id \in Attempts |-> 0]
    /\ retired = {}
    /\ receipt = [key \in Keys |-> EmptyReceipt]
    /\ decision = [id \in Attempts |-> EmptyDecision]
    /\ policy = FALSE
    /\ host = "fresh"

Submit(id, key, data, kind) ==
    /\ phase[id] = "idle"
    /\ request' = [request EXCEPT ![id] = [key |-> key, data |-> data, kind |-> kind]]
    /\ phase' = [phase EXCEPT ![id] = "waiting"]
    /\ UNCHANGED <<durable, decision, policy, host>>

RejectInput(id) ==
    /\ Online /\ phase[id] = "waiting"
    /\ request[id].kind \notin ValidKinds
    /\ phase' = [phase EXCEPT ![id] = "settled"]
    /\ decision' = [decision EXCEPT ![id] =
        Decision(IF request[id].kind = "anonymous" THEN "401" ELSE "400",
                 EmptyReceipt, EmptyReceipt, FALSE)]
    /\ UNCHANGED <<request, durable, policy, host>>

Admit(id) ==
    LET key == request[id].key
        data == request[id].data
        prior == receipt[key]
        covered == policy /\ data = 1
        status == IF prior # EmptyReceipt
                  THEN IF prior[2] = data THEN "201" ELSE "409"
                  ELSE IF covered
                       THEN IF request[id].kind = "named" THEN "400" ELSE "403"
                       ELSE "pending"
    IN
    /\ Online /\ phase[id] = "waiting"
    /\ request[id].kind \in ValidKinds
    /\ ((covered /\ prior = EmptyReceipt) \/
        (\A other \in Attempts : phase[other] = "claimed" => request[other].key # key))
    /\ phase' = [phase EXCEPT ![id] = IF status = "pending" THEN "claimed" ELSE "settled"]
    /\ decision' = [decision EXCEPT ![id] =
        Decision(status, IF status = "201" THEN prior ELSE EmptyReceipt, prior, covered)]
    /\ UNCHANGED <<request, durable, policy, host>>

Commit(id, delivered) ==
    LET data == request[id].data
        key == request[id].key
    IN
    /\ Online /\ phase[id] = "claimed"
    /\ phase' = [phase EXCEPT ![id] = "settled"]
    /\ catalogue' = [catalogue EXCEPT ![id] = data]
    /\ receipt' = [receipt EXCEPT ![key] = <<id, data>>]
    /\ decision' = [decision EXCEPT ![id].status = IF delivered THEN "201" ELSE "lost",
                                     ![id].body = IF delivered THEN <<id, data>> ELSE EmptyReceipt]
    /\ UNCHANGED <<request, retired, policy, host>>

Abort(id) ==
    /\ Online /\ phase[id] = "claimed"
    /\ phase' = [phase EXCEPT ![id] = "settled"]
    /\ decision' = [decision EXCEPT ![id].status = "aborted"]
    /\ UNCHANGED <<request, durable, policy, host>> \* abort preserves durable state

ChangePolicy ==
    /\ policy' = ~policy
    /\ UNCHANGED <<request, phase, durable, decision, host>>

Modify(id) ==
    /\ Online /\ catalogue[id] # 0
    /\ catalogue' = [catalogue EXCEPT ![id] = 3 - @]
    /\ UNCHANGED <<request, phase, retired, receipt, decision, policy, host>>

Delete(id) ==
    /\ Online /\ catalogue[id] # 0
    /\ catalogue' = [catalogue EXCEPT ![id] = 0]
    /\ retired' = retired \cup {id}
    /\ UNCHANGED <<request, phase, receipt, decision, policy, host>>

Restart ==
    /\ host = "fresh"
    /\ host' = "offline"
    /\ UNCHANGED <<request, phase, durable, decision, policy>>

Recover ==
    /\ host = "offline"
    /\ host' = "recovered"
    /\ UNCHANGED <<request, phase, durable, decision, policy>>

Decide(id) == RejectInput(id) \/ Admit(id)
Finish(id) == Commit(id, TRUE) \/ Commit(id, FALSE) \/ Abort(id)
Next ==
    \/ \E id \in Attempts, key \in Keys, data \in Payloads, kind \in Kinds :
        Submit(id, key, data, kind)
    \/ \E id \in Attempts : Decide(id) \/ Finish(id) \/ Modify(id) \/ Delete(id)
    \/ ChangePolicy \/ Restart \/ Recover

Spec ==
    /\ Init /\ [][Next]_vars
    /\ \A id \in Attempts : WF_vars(Decide(id)) /\ WF_vars(Finish(id))
    /\ WF_vars(Recover)

Isolated(id, status) ==
    /\ decision[id].status = status
    /\ decision[id].body = EmptyReceipt
    /\ decision[id].prior = EmptyReceipt
    /\ id \notin Seen

AuthorizationIsolated ==
    \A id \in Attempts : request[id].kind = "anonymous" =>
        /\ phase[id] # "claimed"
        /\ phase[id] = "settled" => Isolated(id, "401")

InvalidRequestsIsolated ==
    \A id \in Attempts : request[id].kind = "invalid" =>
        /\ phase[id] # "claimed"
        /\ phase[id] = "settled" => Isolated(id, "400")

AtomicCommit ==
    /\ \A id \in Seen :
        /\ receipt[request[id].key] = <<id, request[id].data>>
        /\ decision[id].status \in {"201", "lost"}
        /\ decision[id].status = "201" => decision[id].body = receipt[request[id].key]
    /\ \A key \in Keys : receipt[key] # EmptyReceipt =>
        \E id \in Seen : request[id].key = key /\ receipt[key] = <<id, request[id].data>>

ExactReplay ==
    \A id \in Attempts :
        LET prior == decision[id].prior IN
        prior # EmptyReceipt /\ prior[2] = request[id].data =>
            /\ decision[id].status = "201"
            /\ decision[id].body = prior
            /\ receipt[request[id].key] = prior
            /\ id \notin Seen

ConflictIsReadOnly ==
    \A id \in Attempts :
        LET prior == decision[id].prior IN
        prior # EmptyReceipt /\ prior[2] # request[id].data =>
            /\ decision[id].status = "409"
            /\ decision[id].body = EmptyReceipt
            /\ receipt[request[id].key] = prior
            /\ id \notin Seen

ApprovalPrecedence ==
    \A id \in Attempts :
        decision[id].covered =>
            LET prior == decision[id].prior
                status == decision[id].status
            IN IF prior = EmptyReceipt
               THEN /\ id \notin Seen
                    /\ status = (IF request[id].kind = "named" THEN "400" ELSE "403")
               ELSE status \in {"201", "409"}

AbortIsReadOnly ==
    \A id \in Attempts : decision[id].status = "aborted" =>
        /\ id \notin Seen
        /\ \A key \in Keys : receipt[key][1] # id

EverySubmittedAttemptSettles ==
    \A id \in Attempts : (phase[id] = "waiting") ~> (phase[id] = "settled")
====
~~~

~~~tlacfg ProductCreate.cfg =
SPECIFICATION Spec
INVARIANT AuthorizationIsolated
INVARIANT InvalidRequestsIsolated
INVARIANT AtomicCommit
INVARIANT ExactReplay
INVARIANT ConflictIsReadOnly
INVARIANT ApprovalPrecedence
INVARIANT AbortIsReadOnly
PROPERTY EverySubmittedAttemptSettles
~~~
