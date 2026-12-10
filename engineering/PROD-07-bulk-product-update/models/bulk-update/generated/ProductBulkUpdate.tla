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
