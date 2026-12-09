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
