# PROD-07 bulk transaction

## Purpose, scope and boundaries

Bulk update consumes one expected version for each requested product. PostgreSQL owns the product rows, row locks, and outbox. The model checks the transaction boundary shared by bulk update, single-product update, and deletion. It uses native TLA+ to exercise lock interleavings and check deadlock and eventual completion directly with the repository's existing TLC runner.

## Requirement and property intent traceability

| Requirement | Intent | Checked property |
| --- | --- | --- |
| `PROD-07-ISOLATION` | `PROD-07-ISOLATION-PI1` | `AdmissionIsolation` |
| `PROD-07-VALIDATION` | `PROD-07-VALIDATION-PI1` | `AdmissionIsolation` |
| `PROD-07-NOTFOUND` | `PROD-07-NOTFOUND-PI1` | `PresentLocks` and `CatalogueMatchesSuccess` |
| `PROD-07-CONFLICT` | `PROD-07-CONFLICT-PI1` | `MatchingVersions`, `OneVersionConsumer`, and `NoLockCycle` |
| `PROD-07-CONFLICT` | `PROD-07-CONFLICT-PI2` | `EventuallySettles` |
| `PROD-07-COMMIT` | `PROD-07-COMMIT-PI1` | `ExactEventSet` and `CatalogueMatchesSuccess` |
| `PROD-07-ROLLBACK` | `PROD-07-ROLLBACK-PI1` | `ExactEventSet` and `CatalogueMatchesSuccess` |

## Actors and state ownership

The primary actor is an API bulk update. A peer can perform a bulk update, single-product update or deletion. A third actor replays the original successful bulk request. PostgreSQL owns shared committed rows and event records. Each request owns its immutable inputs, transaction phase and held locks.

## State and initialization

Product IDs 1–3 exist at version 1. Product 4 is absent. Zero denotes absence. IDs are immutable. Requests start waiting with no locks or persisted effects. Each request supplies version 1 for every target.

## Actions, guards and transitions

| Action | Guard and effect |
| --- | --- |
| `RejectAdmission` | Settles a denied or invalid request before database access. |
| `Begin` | Starts a valid transaction. |
| `Acquire` | Locks the next existing target in ascending ID order if no peer holds it. |
| `RejectMissing` | Releases locks and settles when the next target is absent. |
| `RejectStale` | Releases locks and settles when all targets are locked but any version differs. |
| `Stage` | Stages a mutation only while all targets are locked at the expected versions. |
| `Rollback` | Discards a staged attempt and releases all its locks. |
| `Commit` | Publishes all committed product and outbox changes together, then releases the locks. |
| `RetireRetry` | Skips the replay when the primary request never committed. |

## Atomicity boundaries

Staging and rejection affect only request-local state. The commit transition changes the catalogue and its corresponding durable events together. An independent database session can observe before or after that transition.

## Safety invariants

A denied or invalid attempt cannot acquire locks or enter a write phase. Only present rows are held. Successful requests consume each expected version at most once. Catalogue versions and durable event records must exactly match independently projected successful request outcomes, with original versions and no extra effects for other products. An absent row must stay absent when none of the modeled operations owns a creation boundary.

## Liveness properties

`EventuallySettles` checks that all modeled requests eventually reach a terminal outcome. `NoLockCycle` checks that some request can advance in every nonterminal state. The terminal stutter represents no remaining attempts.

## Fairness assumptions

Weak fairness of the aggregate `Advance` relation excludes permanent delay when work stays enabled. The finite attempts exhaust all competing work. No positive duration or per-request scheduling guarantee is inferred.

## Failure and recovery

The transaction can roll back after staging, including on an outbox-insert fault, without changing committed state. A retry of a successfully committed request supplies the original expected versions. A real failure around acknowledgement can produce an unknown client outcome. When the transaction actually committed, stale versions prevent another committed update or event. Publisher confirmation and stable identities across delivery attempts remain owned by [PROD-04](../../../PROD-04-reliable-product-update-event-publication/requirements.md).

## Concurrency scenarios

TLC enumerates every two-product scope for the primary and every compatible peer scope, including disjoint targets, one shared target, and identical bulk scopes. It interleaves acquiring locks with a peer's update, deletion, or competing bulk transaction. Lock admission and reads are observed in PostgreSQL tests with controlled barriers.

## Abstractions and bounds

The primary can be valid, invalid or denied. The peer is valid. The model captures stale retries and overlap on the same initial version. Multi-version history across independent successful request generations is inherited from PROD-03 and is exercised at the database boundary. A durable identity is abstracted by operation, request and product. Hashes, UUID generation and real payloads remain implementation checks.

## Implementation observables

The API observes success or a rejected attempt with an actionable error. An independent PostgreSQL session observes product versions and event records at the durable boundary. SQL failure injection tests rollback after staged mutations. HTTP authentication and runtime diagnostics are observed separately in implementation tests.

## Known limitations

An ordered SQL query can lock later existing products even when a lower ID is absent. The model may settle at the first ascending missing ID. The model therefore supplies safety and lock-order evidence, with HTTP error precedence and specific wait behavior covered separately. It does not derive response latency, validate deployed configuration, simulate SQL or prove publisher recovery again.

## Executable formal source

```tla ProductBulkUpdate.tla =
---- MODULE ProductBulkUpdate ----
EXTENDS Integers, FiniteSets

Products == 1..4
InitiallyPresent == 1..3
Requests == {"bulk", "peer", "retry"}
Pairs == { ps \in SUBSET Products : Cardinality(ps) = 2 }
Rejections == {"denied", "invalid", "missing", "stale", "rolledBack"}
Outcomes == Rejections \cup {"committed"}

VARIABLES targets, kind, disposition, attempts, versions, events

vars == <<targets, kind, disposition, attempts, versions, events>>
requestInput == <<targets, kind, disposition>>
catalogue == <<versions, events>>

Attempt(phase) == [status |-> phase, held |-> {}]
Settle(r, phase) == attempts' = [attempts EXCEPT ![r] = Attempt(phase)]
Remaining(r) == targets[r] \ attempts[r].held
Expected(r, p) == 1
VersionMatches(r, p) == versions[p] = Expected(r, p)
EarlierProduct(p, q) == p < q
NextProduct(r, p) == \A q \in Remaining(r) : q = p \/ EarlierProduct(p, q)
Unlocked(r, p) == \A other \in Requests \ {r} : p \notin attempts[other].held
MayStart(r) ==
    /\ attempts[r].status = "waiting"
    /\ (r # "retry" \/ attempts["bulk"].status = "committed")

Init ==
    /\ \E bulkScope \in Pairs, peerKind \in {"bulk", "update", "delete"},
          admission \in {"valid", "denied", "invalid"} :
        \E peerScope \in (IF peerKind = "bulk" THEN Pairs ELSE {{p} : p \in Products}) :
            /\ targets = [r \in Requests |-> IF r = "peer" THEN peerScope ELSE bulkScope]
            /\ kind = [r \in Requests |-> IF r = "peer" THEN peerKind ELSE "bulk"]
            /\ disposition = [r \in Requests |-> IF r = "peer" THEN "valid" ELSE admission]
    /\ attempts = [r \in Requests |-> Attempt("waiting")]
    /\ versions = [p \in Products |-> IF p \in InitiallyPresent THEN 1 ELSE 0]
    /\ events = {}

RejectAdmission(r) ==
    /\ MayStart(r)
    /\ disposition[r] # "valid"
    /\ Settle(r, disposition[r])
    /\ UNCHANGED catalogue

Begin(r) ==
    /\ MayStart(r)
    /\ disposition[r] = "valid"
    /\ Settle(r, "locking")
    /\ UNCHANGED catalogue

Acquire(r) ==
    /\ attempts[r].status = "locking"
    /\ \E p \in Remaining(r) :
        /\ NextProduct(r, p)
        /\ versions[p] # 0
        /\ Unlocked(r, p)
        /\ attempts' = [attempts EXCEPT ![r].held = @ \cup {p}]
    /\ UNCHANGED catalogue

RejectMissing(r) ==
    /\ attempts[r].status = "locking"
    /\ \E p \in Remaining(r) : NextProduct(r, p) /\ versions[p] = 0
    /\ Settle(r, "missing")
    /\ UNCHANGED catalogue

RejectStale(r) ==
    /\ attempts[r].status = "locking"
    /\ attempts[r].held = targets[r]
    /\ \E p \in targets[r] : ~VersionMatches(r, p)
    /\ Settle(r, "stale")
    /\ UNCHANGED catalogue

Stage(r) ==
    /\ attempts[r].status = "locking"
    /\ attempts[r].held = targets[r]
    /\ \A p \in targets[r] : VersionMatches(r, p)
    /\ attempts' = [attempts EXCEPT ![r].status = "staged"]
    /\ UNCHANGED catalogue

Rollback(r) ==
    /\ attempts[r].status = "staged"
    /\ Settle(r, "rolledBack")
    /\ UNCHANGED catalogue

Event(r, p) ==
    IF kind[r] = "delete" THEN <<"delete", r, p, versions[p]>>
    ELSE <<"update", r, p, versions[p] + 1>>

Commit(r) ==
    /\ attempts[r].status = "staged"
    /\ Settle(r, "committed")
    /\ versions' = [p \in Products |->
        IF p \in targets[r] THEN IF kind[r] = "delete" THEN 0 ELSE versions[p] + 1
        ELSE versions[p]]
    /\ events' = events \cup {Event(r, p) : p \in targets[r]}

RetireRetry ==
    /\ attempts["retry"].status = "waiting"
    /\ attempts["bulk"].status \in Rejections
    /\ Settle("retry", "skipped")
    /\ UNCHANGED catalogue

Advance ==
    /\ UNCHANGED requestInput
    /\ (RetireRetry \/ \E r \in Requests :
            RejectAdmission(r) \/ Begin(r) \/ Acquire(r) \/ RejectMissing(r)
            \/ RejectStale(r) \/ Stage(r) \/ Rollback(r) \/ Commit(r))

Finished ==
    \A r \in Requests : attempts[r].status \in Outcomes \cup {"skipped"}

Next == Advance \/ (Finished /\ UNCHANGED vars)
Spec == Init /\ [][Next]_vars /\ WF_vars(Advance)

\* The outcome and committed-state oracles are independent of Commit and Event.
Committed == {r \in Requests : attempts[r].status = "committed"}
Consumers(p) == {r \in Committed : p \in targets[r]}
UpdateConsumers(p) == {r \in Consumers(p) : kind[r] # "delete"}
DeleteConsumers(p) == Consumers(p) \ UpdateConsumers(p)
HistoricalEvents(r) ==
    IF kind[r] = "delete" THEN {<<"delete", r, p, Expected(r, p)>> : p \in targets[r]}
    ELSE {<<"update", r, p, Expected(r, p) + 1>> : p \in targets[r]}

AdmissionIsolation ==
    \A r \in Requests :
        disposition[r] # "valid" =>
            /\ attempts[r].status \in {"waiting", "skipped", disposition[r]}
            /\ attempts[r].held = {}

PresentLocks ==
    \A r \in Requests : \A p \in attempts[r].held : versions[p] # 0

MatchingVersions ==
    \A r \in Requests :
        attempts[r].status = "staged" =>
            \A p \in targets[r] : versions[p] = Expected(r, p)

OneVersionConsumer ==
    /\ \A p \in Products : Cardinality(Consumers(p)) <= 1
    /\ "retry" \notin Committed

ExactEventSet == events = UNION {HistoricalEvents(r) : r \in Committed}

CatalogueMatchesSuccess ==
    \A p \in Products :
        IF p \notin InitiallyPresent \/ DeleteConsumers(p) # {}
        THEN versions[p] = 0
        ELSE versions[p] = 1 + Cardinality(UpdateConsumers(p))

NoLockCycle == Finished \/ ENABLED Advance
EventuallySettles == <>Finished
====
```

```tlacfg ProductBulkUpdate.cfg =
SPECIFICATION Spec
INVARIANT AdmissionIsolation
INVARIANT PresentLocks
INVARIANT MatchingVersions
INVARIANT OneVersionConsumer
INVARIANT ExactEventSet
INVARIANT CatalogueMatchesSuccess
INVARIANT NoLockCycle
PROPERTY EventuallySettles
```

## Verification

Use the [native verification plan](verification-plan.json) with TLC 2.19, Java and the reviewed TLA+ tools 1.7.4 jar. The checker exhausts the finite graph. TLC deadlock checking is enabled. The model stutters only after every attempt settles, and `NoLockCycle` also asserts that all nonterminal states have enabled work. The [mutation plan](mutation-plan.json) reverses acquisition for the competing bulk request to test that the check detects a reachable lock cycle.
