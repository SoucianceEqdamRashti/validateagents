# PROD-05 product deletion and durable publication

## Purpose, scope and boundaries

Verify a version-conditional product deletion, its atomic deletion event, and recoverable publication. The existing update outbox appears only as durable evidence of the update that produced the deleted version. Native TLA+ lets the same bounded state graph verify safety and conditional liveness with explicit fairness.

## Requirement and property intent traceability

| Requirement | Property |
|---|---|
| `PROD-05-COMMIT` and `PROD-05-COMMIT-PI1` | `AtomicDeletion` requires one event for a committed deletion, carrying that request's observed version and the database timestamp. `UpdateHistory` checks that the preceding update event is preserved. |
| `PROD-05-RACE` and `PROD-05-RACE-PI1` | `OneWinner` rules out two successful writes for the same observed version, including an update against a delete and two deletes. |
| `PROD-05-ROLLBACK` and `PROD-05-ROLLBACK-PI1` | `AtomicDeletion` ties absence and event persistence to the successful delete. Rejection, rollback, and a lost comparison leave no event of their own. |
| `PROD-05-RETRY` and `PROD-05-RETRY-PI1` | `StableAttempts` compares publisher observations, including after a worker restarts, with the original durable record. |
| `PROD-05-DELIVERY` and `PROD-05-DELIVERY-PI1` | `EventuallyPublished` requires eventual durable confirmation under sustained availability and fair processing. |
| `PROD-05-DELIVERY` and `PROD-05-DELIVERY-PI2` | `AtomicDeletion` requires that the committed record survive worker restart. `ValidCompletion` requires a positive response and a current claim for settlement. |

## Actors and state ownership

One update request and two delete requests first observe committed state independently. PostgreSQL owns product existence, its version, prior update history, the deletion record and its scheduling state. Each worker owns a volatile attempt. The environment controls publisher availability. The set of observed payloads and the completion monitor are verification observations.

## State and initialization

The product begins at version 1. Each request is new. The two outboxes and worker attempts are empty. The publisher starts unavailable. Logical commit times 1 and 2 distinguish deletion timestamps without bounding how often an event is attempted.

## Actions, guards and transitions

| Action | Guard and effect |
|---|---|
| `Admit`, `Reject`, `Lose` | Observe a version, deny before any write, or distinguish a matched request that loses the storage comparison. |
| `CommitUpdate`, `CommitDelete`, `Rollback` | Require an unchanged observed version for a successful write. Commit the row change and ledger entry together, or leave both unchanged. |
| `Claim`, `Mature`, `Restart` | Claim an eligible row, make retry or lease expiry eligible, or discard a worker's in-memory attempt while preserving the database. |
| `BeginSend`, `Confirm`, `Unconfirmed`, `Settle` | Observe a payload, model positive or uncertain publication outcomes, and fence durable settlement by the active claim. |
| `PublisherMode` | Switch external availability independently of the database. |

## Atomicity boundaries

The version comparison and each committed write form one action that changes both the product and its corresponding durable record. A rolled-back write leaves committed state unchanged. Claim acquisition and settlement are separate durable actions. Publisher acceptance and acknowledgement can be separated by a restart or failure.

## Safety invariants

A committed deletion is the only cause of durable absence. The winning request and stored version identify the event, independent of the write action expression. An earlier update's resulting version can equal the later deletion's observed version. Publisher observations match the durable deletion record even when the acknowledgement is uncertain. Only a current positive settlement can mark the event complete.

## Liveness properties

When a deletion has committed and the publisher remains available eventually, the event must become durably confirmed on a fair schedule. Arbitrary outages carry no deadline. The conditional property checks progression to completion and does not infer a delivery guarantee from the absence of a deadlock.

## Fairness assumptions

Retry and lease maturity are weakly fair. Claiming, starting the current claim, confirming it and settling it are strongly fair when repeatedly enabled. These assumptions represent continued processing and opportunities to complete a current attempt despite interruptions. There is no fairness assumption that brings the publisher online. Availability is an explicit premise of the temporal property.

## Failure and recovery

An unconfirmed attempt includes the case where the publisher accepted an event before acknowledgement was lost. Retrying preserves the entire durable payload. Restart clears only the worker's in-memory phase. A newer claim fences an old worker's late result. Terminal product state and settled outbox state remain represented while the environment can still change publisher availability.

## Concurrency scenarios

An update and a delete can both observe version 1. Either can win the compare-and-set. The other request loses. If the update wins, a new delete can observe version 2 and commit a separate deletion event carrying version 2 without dropping prior update evidence. Two delete requests can also observe the same version before either commits.

## Abstractions and bounds

TLC enumerates one product, one update request, two delete requests, at most two product versions, two symbolic commit timestamps, and two worker slots. A request identity stands for the associated UUID and remains independent of the product version. A worker slot stands for claim identity while that worker has one attempt; the slot is reused only after the old attempt has cleared. The set of publisher observations permits arbitrarily repeated sends in a finite graph. There is no depth constraint or symmetry reduction.

## Implementation observables

Observe successful and rejected HTTP statuses and compare the product and both outboxes through an independent PostgreSQL session. Hold competing writes after a matching read, then release them in both orders. Force a persistence error before commit to observe PostgreSQL rollback. Compare payloads seen by the controlled publisher before and after disposal and restart of an application host with the same database. Clock maturity is a test-controlled observation of database scheduling; it has no production control API.

## Known limitations

The model abstracts authentication and header parsing as request admission. HTTP representations, SQL execution, migration compatibility, database clock precision, tracing and actual transport delivery require separate evidence. The model covers one product, so neither unbounded UUID uniqueness nor cross-product scheduling fairness is established. Event observations allow at-least-once delivery with duplicates. Cross-kind publication order is outside the contract.

## Executable formal source

```tla ProductDeletion.tla =
---- MODULE ProductDeletion ----
EXTENDS Naturals, FiniteSets

Requests == {"update", "deleteA", "deleteB"}
Deletes == Requests \ {"update"}
Workers == 1..2
Times == 1..2
NoEvent == [id |-> "none", product |-> 0, version |-> 0, at |-> 0]
Event(r, v, t) == [id |-> r, product |-> 1, version |-> v, at |-> t]

VARIABLES request, version, updateEventVersion, deletion, deletionTime,
          owner, eligible, worker, available, sent, published, settlement

catalogue == <<version, updateEventVersion, deletion, deletionTime>>
schedule == <<owner, eligible>>
delivery == <<worker, available, sent, published, settlement>>
relay == <<schedule, delivery>>
vars == <<request, catalogue, relay>>

Init ==
    /\ request = [r \in Requests |-> [stage |-> "new", base |-> 0]]
    /\ version = 1 /\ updateEventVersion = 0
    /\ deletion = NoEvent /\ deletionTime = 0
    /\ owner = 0 /\ eligible = FALSE
    /\ worker = [w \in Workers |-> "idle"]
    /\ available = FALSE /\ sent = {}
    /\ published = FALSE /\ settlement = [current |-> FALSE, confirmed |-> FALSE]

Admit(r) ==
    /\ request[r].stage = "new" /\ version > 0
    /\ request' = [request EXCEPT ![r] = [stage |-> "matched", base |-> version]]
    /\ UNCHANGED <<catalogue, relay>>

Reject(r) ==
    /\ request[r].stage = "new"
    /\ request' = [request EXCEPT ![r].stage = "rejected"]
    /\ UNCHANGED <<catalogue, relay>>

Lose(r) ==
    /\ request[r].stage = "matched" /\ request[r].base # version
    /\ request' = [request EXCEPT ![r].stage = "lost"]
    /\ UNCHANGED <<catalogue, relay>>

Rollback(r) ==
    /\ request[r].stage = "matched" /\ request[r].base = version
    /\ request' = [request EXCEPT ![r].stage = "rolledBack"]
    /\ UNCHANGED <<catalogue, relay>>

CommitUpdate ==
    /\ request["update"].stage = "matched" /\ request["update"].base = version
    /\ version' = version + 1 /\ updateEventVersion' = version + 1
    /\ request' = [request EXCEPT !["update"].stage = "committed"]
    /\ UNCHANGED <<deletion, deletionTime, relay>>

CommitDelete(r, t) ==
    /\ r \in Deletes /\ request[r].stage = "matched"
    /\ request[r].base = version
    /\ request' = [request EXCEPT ![r].stage = "committed"]
    /\ version' = 0 /\ deletionTime' = t
    /\ deletion' = Event(r, version, t)
    /\ eligible' = TRUE
    /\ UNCHANGED <<updateEventVersion, owner, delivery>>

Pending == deletion # NoEvent /\ ~published

Claim(w) ==
    /\ Pending /\ eligible /\ worker[w] = "idle"
    /\ owner' = w /\ eligible' = FALSE
    /\ worker' = [worker EXCEPT ![w] = "claimed"]
    /\ UNCHANGED <<request, catalogue, available, sent, published, settlement>>

Mature ==
    /\ Pending /\ ~eligible
    /\ eligible' = TRUE
    /\ UNCHANGED <<request, catalogue, owner, delivery>>

BeginSend(w) ==
    /\ worker[w] = "claimed"
    /\ worker' = [worker EXCEPT ![w] = "sending"]
    /\ sent' = sent \cup {deletion}
    /\ UNCHANGED <<request, catalogue, schedule, available, published, settlement>>

Confirm(w) ==
    /\ worker[w] = "sending" /\ available
    /\ worker' = [worker EXCEPT ![w] = "confirmed"]
    /\ UNCHANGED <<request, catalogue, schedule, available, sent, published, settlement>>

Unconfirmed(w) ==
    /\ worker[w] = "sending"
    /\ worker' = [worker EXCEPT ![w] = "idle"]
    /\ IF owner = w THEN /\ owner' = 0 /\ eligible' = FALSE
                    ELSE UNCHANGED schedule
    /\ UNCHANGED <<request, catalogue, available, sent, published, settlement>>

Settle(w) ==
    /\ worker[w] = "confirmed"
    /\ worker' = [worker EXCEPT ![w] = "idle"]
    /\ IF owner = w
          THEN /\ published' = TRUE /\ owner' = 0 /\ eligible' = FALSE
               /\ settlement' = [current |-> owner = w, confirmed |-> worker[w] = "confirmed"]
          ELSE UNCHANGED <<published, schedule, settlement>>
    /\ UNCHANGED <<request, catalogue, available, sent>>

Restart(w) ==
    /\ worker[w] # "idle"
    /\ worker' = [worker EXCEPT ![w] = "idle"]
    /\ UNCHANGED <<request, catalogue, schedule, available, sent, published, settlement>>

PublisherMode ==
    /\ available' = ~available
    /\ UNCHANGED <<request, catalogue, schedule, worker, sent, published, settlement>>

ClaimAny == \E w \in Workers : Claim(w)
StartCurrent == \E w \in Workers : owner = w /\ BeginSend(w)
ConfirmCurrent == \E w \in Workers : owner = w /\ Confirm(w)
SettleCurrent == \E w \in Workers : owner = w /\ Settle(w)

Next ==
    \/ \E r \in Requests : Admit(r) \/ Reject(r) \/ Lose(r) \/ Rollback(r)
    \/ CommitUpdate
    \/ \E r \in Deletes, t \in Times : CommitDelete(r, t)
    \/ ClaimAny \/ Mature \/ PublisherMode
    \/ \E w \in Workers : BeginSend(w) \/ Confirm(w) \/ Unconfirmed(w) \/ Settle(w) \/ Restart(w)

Spec ==
    /\ Init /\ [][Next]_vars
    /\ WF_vars(Mature) /\ SF_vars(ClaimAny) /\ SF_vars(StartCurrent)
    /\ SF_vars(ConfirmCurrent) /\ SF_vars(SettleCurrent)

Winners == {r \in Requests : request[r].stage = "committed"}
DeleteWinners == Winners \cap Deletes
OneWinner == \A r, s \in Winners : r = s \/ request[r].base # request[s].base

AtomicDeletion ==
    /\ Cardinality(DeleteWinners) <= 1
    /\ ((version = 0) <=> (DeleteWinners # {}))
    /\ IF DeleteWinners = {}
       THEN deletion = NoEvent /\ deletionTime = 0
       ELSE \A r \in DeleteWinners :
            /\ deletion.id = r /\ deletion.product = 1
            /\ deletion.version = request[r].base
            /\ deletion.at = deletionTime /\ deletionTime \in Times

UpdateHistory ==
    /\ IF "update" \in Winners
       THEN updateEventVersion = request["update"].base + 1
       ELSE updateEventVersion = 0
    /\ (version # 0) => version = IF updateEventVersion = 0 THEN 1 ELSE updateEventVersion

StableAttempts == sent \subseteq {deletion} /\ NoEvent \notin sent
ValidCompletion == published => settlement.current /\ settlement.confirmed /\ deletion \in sent

EventuallyPublished == (<>[]available) => (Pending ~> published)

====
```

```tlacfg ProductDeletion.cfg =
SPECIFICATION Spec
INVARIANT OneWinner
INVARIANT AtomicDeletion
INVARIANT UpdateHistory
INVARIANT StableAttempts
INVARIANT ValidCompletion
PROPERTY EventuallyPublished
```
