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
