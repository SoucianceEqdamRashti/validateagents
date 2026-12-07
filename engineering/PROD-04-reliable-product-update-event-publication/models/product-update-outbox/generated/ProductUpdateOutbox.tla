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
