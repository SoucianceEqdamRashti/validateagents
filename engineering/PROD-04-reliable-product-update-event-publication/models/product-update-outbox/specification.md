# Product update and event publication

## Purpose, scope and boundaries

Model the PostgreSQL transaction and the background publishing protocol together. The boundary starts at a parsed update, delegates authentication and request validation to admission, and ends at durable completion after a positive publisher response. The model treats PostgreSQL as the authority for product versions, immutable events, and the current claim. The publisher records its independent observations.

Native TLA+ lets the model directly express strong fairness for per-event progress despite competing and periodically enabled actions. The pinned Quint governance runner requires Java 21 and its translation stack. The local verified runtime is Java 17 with the native TLC jar.

## Requirement and property intent traceability

| Requirement | Property intent | Property |
| --- | --- | --- |
| `PROD-04-REJECT` | `PROD-04-REJECT-PI1` | `RejectedUnaffected` |
| `PROD-04-ROLLBACK` | `PROD-04-ROLLBACK-PI1` | `RollbackUnaffected` |
| `PROD-04-RESTART` | `PROD-04-RESTART-PI1` | `RetainedOnRestart` |
| `PROD-04-ATOMIC` | `PROD-04-ATOMIC-PI1` | `Atomic` |
| `PROD-04-OUTAGE` | `PROD-04-OUTAGE-PI1` | `PublisherDoesNotGateWrite` |
| `PROD-04-RACE` | `PROD-04-RACE-PI1` | `OneWinner` |
| `PROD-04-RETRY` | `PROD-04-RETRY-PI1` | `StableIdentity` |
| `PROD-04-PROCESS` | `PROD-04-PROCESS-PI1` | `PositiveConfirmation` |
| `PROD-04-PROCESS` | `PROD-04-PROCESS-PI1` | `FencedResults` |
| `PROD-04-RECOVERY` | `PROD-04-RECOVERY-PI1` | `EventualPublication` |

The manifest maps the named checks to the authoritative property intent IDs. The state-transition model abstracts diagnostics, which require direct application tests.

## Actors and state ownership

The API requests hold admission, snapshot version and outcome. PostgreSQL holds the product, outbox records and the claim metadata. Each sequential relay worker holds its in-flight attempt alone in memory. The publisher independently observes attempted payloads, recorded sends and positive confirmations. The environment controls publisher reachability and determines when database clock delays have elapsed.

## State and initialization

An existing product starts at version zero with no events in scope. Two requests start unread. No transaction or relay attempt is active. The publisher starts unavailable. Independent markers track identity mismatches in observed attempts, invalid completion, stale writes and restart data loss.

## Actions, guards and transitions

| Actions | Observation |
| --- | --- |
| Read, Reject, Prepare, Lose, Commit, Rollback | Rejected request and CAS loser have no persistent effects. Commit advances version and inserts the matching event together. A storage failure after preparation leaves the committed snapshot alone. |
| Claim, Mature | Claim exclusively updates the durable owner for an eligible event. Maturity abstracts lease expiry or a retry becoming due. |
| Observe, Resolve | Publisher observation distinguishes success, failure and unknown delivery. Only the original current attempt applies the result to the row. |
| Crash | Discard one attempt without touching durable rows. |
| PublisherMode | Move between available and unavailable publisher states. The recovery property applies when availability persists. |
| Idle | Model quiescence. |

## Atomicity boundaries

Prepare models a successful private compare-and-set while PostgreSQL holds the update lock. Readers see the last committed version. Commit advances the product and installs the outbox row atomically. Rollback never exposes either private write. Claim and a fenced terminal state update are separate transactions. Publishing is outside these transactions and observes the stable event even if the worker has lost ownership.

## Safety invariants

Atomic derives the expected outbox contents from committed requests and cross-checks the current product. RejectedUnaffected and RollbackUnaffected compare rows against independently recorded terminal outcomes. PublisherDoesNotGateWrite checks whether a valid and otherwise eligible request can prepare during an outage. OneWinner checks distinct claimed base versions and verifies the persisted version derives from the admitted base. StableIdentity compares attempts against the independent commit ledger. PositiveConfirmation compares each new durable completion against the response carried by its independent publisher observation. FencedResults observes the transition on stale resolution and rejects durable changes. RetainedOnRestart monitors durable rows across crashes.

## Liveness properties

If a committed event is still pending when the publisher becomes sustainably available and processing can continue along the fair behavior, that event eventually becomes durably published. The temporal property assumes continual publisher availability after some point. The modeled environment can switch availability repeatedly.

## Fairness assumptions

Weak fairness of each event's clock maturation prevents indefinite retry/lease delays. Weak fairness of each worker's release lets locally held attempts settle or crash and eventually makes slots available. Strong fairness of each event's claim, positive confirmation of a current attempt, and durable completion of a current positively confirmed attempt expresses recurring opportunities under sustained availability. Strong fairness matters because expiry, failure and concurrent processing can repeatedly disable otherwise eligible work. These operational progress assumptions bound the liveness claim.

## Failure and recovery

Negative and uncertain results can both leave the event available for retry. An uncertain result may already have reached the publisher. A positive response followed by crash or an uncommitted outcome write leaves the lease recoverable. An older worker can report after another worker has taken the lease. A stalled worker can complete while its lease has expired if no other worker has replaced its token. Retaining event identity across these paths permits consumer deduplication.

## Concurrency scenarios

Two requests read the same base version before either can prepare, and only the CAS winner can create that version's event. Two workers can claim different rows, or an expired row can move to another worker while the old attempt remains in flight. A late outcome can occur before or after a newer result. The application allows physical duplicates from uncertain and overlapping attempts.

## Abstractions and bounds

The bound includes two requests, one existing product, up to two committed versions and two workers. Names and prices are distinguished by a request-specific payload representative. A version and request identity jointly specify a committed event snapshot, and a request identity stands for the potentially much larger UUID domain. Each worker keeps the current acknowledgement only. A durable completion monitor observes the publisher signal at completion, and an event-level attempted flag witnesses retries. Equivalent failure and uncertain-no-acceptance states share one retry phase. Distinct outcomes are kept when testing unconfirmed acceptance. Each worker has at most one in-flight attempt. Because a worker can reacquire only after clearing its local attempt, worker identity plus the persisted claim models token equality within this bound. A crash clears the old in-memory attempt before the worker slot is reused. Real clock durations, SQL implementation details and identity collisions are abstracted.

## Implementation observables

Map request admission and outcomes to authenticated HTTP operations with a known ETag. Compare product and outbox records in an independent SQL session. Gate concurrent requests after their ETag lookup and before updating. Observe attempts through the publisher double, and use the persisted timestamps or controlled PostgreSQL eligibility to exercise retry and lease takeover. Assert positive acknowledgement and durable completion separately. Restart by disposing the first host and opening another against the same database. Request and clock actions require controlled prerequisites and do not have a production control API.

## Known limitations

No claims are made about transport guarantees outside the publisher interface, throughput, contention on other products, real latency, unbounded operations, or SQL correctness. The diagnostic event contract and credentials are application tests. Durable rows are kept for the duration of this model. Clock maturation abstracts database time without assuming app-server synchronization. The initially unavailable environment also covers an application without a publishing adapter, which can accept updates and retain pending work.

## Executable formal source

```tla ProductUpdateOutbox.tla =
---- MODULE ProductUpdateOutbox ----
EXTENDS Naturals, FiniteSets

Requests == 1..2
Versions == 1..2
Workers == 1..2
Admission == {"allowed", "rejected"}
NoRow == [id |-> 0, version |-> 0, payload |-> 0]
NoWork == [event |-> 0, phase |-> "idle"]
Snapshot(r, e) == [id |-> r, version |-> e, payload |-> r]

VARIABLES requests, version, product, prepared, rows,
          owner, eligible, done, work, attempted, identityDrift, invalidCompletion,
          mode, staleWrite, restartLoss

vars == <<requests, version, product, prepared, rows, owner, eligible, done,
          work, attempted, identityDrift, invalidCompletion, mode, staleWrite, restartLoss>>
db == <<version, product, rows>>
schedule == <<owner, eligible, done>>
publication == <<attempted, identityDrift, invalidCompletion>>
relay == <<owner, eligible, done, work, publication,
           mode, staleWrite, restartLoss>>

Init ==
    /\ requests = [r \in Requests |-> [stage |-> "new", base |-> 0, result |-> 0]]
    /\ version = 0 /\ product = 0 /\ prepared = 0
    /\ rows = [e \in Versions |-> NoRow]
    /\ owner = [e \in Versions |-> 0] /\ eligible = {} /\ done = {}
    /\ work = [w \in Workers |-> NoWork]
    /\ attempted = {} /\ identityDrift = FALSE /\ invalidCompletion = FALSE
    /\ mode = "down" /\ staleWrite = FALSE /\ restartLoss = FALSE

Read(r, admission) ==
    /\ requests[r].stage = "new"
    /\ requests' = [requests EXCEPT ![r].stage = admission,
                                    ![r].base = IF admission = "allowed" THEN version ELSE 0]
    /\ UNCHANGED <<db, prepared, relay>>

Reject(r) ==
    /\ requests[r].stage = "rejected"
    /\ requests' = [requests EXCEPT ![r].stage = "denied"]
    /\ UNCHANGED <<db, prepared, relay>>

ReadyForWrite(r) ==
    /\ requests[r].stage = "allowed"
    /\ prepared = 0
    /\ version < Cardinality(Versions)

Prepare(r) ==
    /\ ReadyForWrite(r)
    /\ requests[r].base = version
    /\ prepared' = r
    /\ UNCHANGED <<requests, db, relay>>

Lose(r) ==
    /\ requests[r].stage = "allowed"
    /\ requests[r].base # version
    /\ requests' = [requests EXCEPT ![r].stage = "lost", ![r].base = 0]
    /\ UNCHANGED <<db, prepared, relay>>

Commit(r) ==
    LET e == version + 1 IN
    /\ prepared = r
    /\ version' = e /\ product' = r /\ prepared' = 0
    /\ requests' = [requests EXCEPT ![r].stage = "committed", ![r].result = e]
    /\ rows' = [rows EXCEPT ![e] = Snapshot(r, e)]
    /\ eligible' = eligible \cup {e}
    /\ UNCHANGED <<owner, done, work, publication, mode, staleWrite, restartLoss>>

Rollback(r) ==
    /\ prepared = r
    /\ prepared' = 0
    /\ requests' = [requests EXCEPT ![r].stage = "rolledBack", ![r].base = 0]
    /\ UNCHANGED <<db, relay>>

Pending(e) == rows[e] # NoRow /\ e \notin done
Current(w) ==
    LET e == work[w].event IN
    IF e = 0 THEN FALSE ELSE owner[e] = w /\ Pending(e)

Claim(w, e) ==
    /\ work[w] = NoWork
    /\ Pending(e) /\ e \in eligible
    /\ owner' = [owner EXCEPT ![e] = w]
    /\ eligible' = eligible \ {e}
    /\ work' = [work EXCEPT ![w] = [event |-> e, phase |-> "claimed"]]
    /\ UNCHANGED <<requests, db, prepared, done, publication, mode, staleWrite, restartLoss>>

Mature(e) ==
    /\ Pending(e) /\ e \notin eligible
    /\ eligible' = eligible \cup {e}
    /\ UNCHANGED <<requests, db, prepared, owner, done, work, publication,
                   mode, staleWrite, restartLoss>>

Observe(w, signal) ==
    LET e == work[w].event
        outgoing == IF e = 0 THEN NoRow ELSE rows[e]
    IN
    /\ work[w].phase = "claimed"
    /\ signal \in {"confirmed", "uncertainAccepted"} => mode = "up"
    /\ attempted' = attempted \cup {e}
    /\ identityDrift' = (identityDrift \/
         ~(\E r \in Requests :
            /\ requests[r].stage = "committed" /\ requests[r].result = e
            /\ outgoing = Snapshot(r, e)))
    /\ work' = [work EXCEPT ![w].phase =
                 IF signal \in {"confirmed", "uncertainAccepted"} THEN signal ELSE "retry"]
    /\ UNCHANGED <<requests, db, prepared, schedule, mode, staleWrite, restartLoss,
                   invalidCompletion>>

Resolve(w, storageWorks) ==
    LET e == work[w].event
        apply == Current(w) /\ storageWorks
        complete == work[w].phase = "confirmed"
    IN
    /\ work[w].phase \in {"confirmed", "retry", "uncertainAccepted"}
    /\ done' = IF apply /\ complete THEN done \cup {e} ELSE done
    /\ owner' = IF apply THEN [owner EXCEPT ![e] = 0] ELSE owner
    /\ eligible' = IF apply THEN eligible \ {e} ELSE eligible
    /\ work' = [work EXCEPT ![w] = NoWork]
    /\ staleWrite' = (staleWrite \/ (~Current(w) /\ schedule' # schedule))
    /\ invalidCompletion' = (invalidCompletion \/
         (e \notin done /\ e \in done' /\ work[w].phase # "confirmed"))
    /\ UNCHANGED <<requests, db, prepared, attempted, identityDrift, mode, restartLoss>>

Crash(w) ==
    /\ work[w] # NoWork
    /\ work' = [work EXCEPT ![w] = NoWork]
    /\ UNCHANGED db
    /\ restartLoss' = (restartLoss \/ db' # db)
    /\ UNCHANGED <<requests, prepared, schedule, publication, mode, staleWrite>>

PublisherMode ==
    /\ mode' = IF mode = "down" THEN "up" ELSE "down"
    /\ UNCHANGED <<requests, db, prepared, schedule, work, publication, staleWrite, restartLoss>>

Idle == UNCHANGED vars
ClaimEvent(e) == \E w \in Workers : Claim(w, e)
Release(w) == Crash(w) \/ \E storageWorks \in BOOLEAN : Resolve(w, storageWorks)
ConfirmCurrent(e) ==
    /\ mode = "up"
    /\ \E w \in Workers : work[w].event = e /\ Current(w) /\ Observe(w, "confirmed")
FinishCurrent(e) ==
    /\ mode = "up"
    /\ \E w \in Workers :
        /\ work[w].event = e /\ work[w].phase = "confirmed" /\ Current(w)
        /\ Resolve(w, TRUE)

Next ==
    \/ \E r \in Requests :
         \/ \E admission \in Admission : Read(r, admission)
         \/ Reject(r) \/ Prepare(r) \/ Lose(r) \/ Commit(r) \/ Rollback(r)
    \/ \E e \in Versions : ClaimEvent(e) \/ Mature(e)
    \/ \E w \in Workers :
         \/ \E signal \in {"confirmed", "failed", "uncertain", "uncertainAccepted"} : Observe(w, signal)
         \/ Release(w)
    \/ PublisherMode
    \/ Idle

Fair ==
    /\ \A e \in Versions : WF_vars(Mature(e)) /\ SF_vars(ClaimEvent(e))
    /\ \A w \in Workers : WF_vars(Release(w))
    /\ \A e \in Versions : SF_vars(ConfirmCurrent(e)) /\ SF_vars(FinishCurrent(e))

Spec == Init /\ [][Next]_vars /\ Fair

Committed == {r \in Requests : requests[r].stage = "committed"}
Explains(r, e) == requests[r].result = e /\ rows[e] = Snapshot(r, e)

Atomic ==
    /\ version = Cardinality(Committed)
    /\ IF version = 0 THEN product = 0 ELSE product \in Committed /\ requests[product].result = version
    /\ \A e \in Versions :
        IF e <= version THEN \E r \in Committed : Explains(r, e) ELSE rows[e] = NoRow

RejectedUnaffected ==
    \A r \in Requests : requests[r].stage \in {"denied", "lost"} =>
        /\ product # r
        /\ \A e \in Versions : rows[e].id # r

PublisherDoesNotGateWrite ==
    \A r \in Requests :
        (mode = "down" /\ ReadyForWrite(r) /\ requests[r].base = version) => ENABLED Prepare(r)

OneWinner ==
    /\ \A r \in Committed : requests[r].result = requests[r].base + 1
    /\ \A r, s \in Committed : requests[r].base = requests[s].base => r = s

StableIdentity == ~identityDrift

RetainedOnRestart == ~restartLoss
PositiveConfirmation == ~invalidCompletion
FencedResults == ~staleWrite

RollbackUnaffected ==
    \A r \in Requests : requests[r].stage = "rolledBack" =>
        /\ product # r
        /\ \A e \in Versions : rows[e].id # r

EventualPublication ==
    (<>[](mode = "up")) => \A e \in Versions : Pending(e) ~> (e \in done)
====
```

```tlacfg ProductUpdateOutbox.cfg =
SPECIFICATION Spec
INVARIANT RejectedUnaffected
INVARIANT RollbackUnaffected
INVARIANT RetainedOnRestart
INVARIANT Atomic
INVARIANT PublisherDoesNotGateWrite
INVARIANT OneWinner
INVARIANT StableIdentity
INVARIANT PositiveConfirmation
INVARIANT FencedResults
PROPERTY EventualPublication
```
