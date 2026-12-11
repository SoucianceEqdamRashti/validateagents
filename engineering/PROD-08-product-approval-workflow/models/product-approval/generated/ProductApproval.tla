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
