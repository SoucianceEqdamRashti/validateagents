------------------------------- MODULE Auth01 -------------------------------
EXTENDS Naturals, Sequences, FiniteSets

Create == "create-product"
Lookup == "get-product"
Targets(endpoint) == IF endpoint = Create THEN {"valid", "invalid"}
                     ELSE {"present", "missing"}
Digests == {"a", "b"}

Token(id, width, kinds, digest) ==
    [id |-> id, width |-> width, kinds |-> kinds, digest |-> digest]

\* Widths and character categories summarize exact parsed values. A digest
\* symbol represents exact-text membership, independent of the shape check.
KeyA == Token("hex64-a", 64, {"lower-hex"}, "a")
KeyB == Token("hex64-b", 64, {"lower-hex"}, "b")
OtherKey == Token("hex64-other", 64, {"lower-hex"}, "other")
Empty == Token("empty", 0, {}, "other")
Space == Token("space-only", 3, {"space"}, "other")
Malformed == Token("non-hex64", 64, {"lower-hex", "non-hex"}, "other")
CommaJoined == Token("comma-joined", 129, {"lower-hex", "comma"}, "other")

Tokens ==
    { KeyA, KeyB, OtherKey, Empty, Space, Malformed, CommaJoined,
      Token("hex1", 1, {"lower-hex"}, "other"),
      Token("hex63", 63, {"lower-hex"}, "other"),
      Token("hex65", 65, {"lower-hex"}, "other"),
      Token("uppercase64", 64, {"lower-hex", "upper-hex"}, "other"),
      Token("non-ascii64", 64, {"lower-hex", "non-ascii"}, "other"),
      Token("tab-only", 1, {"tab"}, "other"),
      Token("leading-space", 65, {"lower-hex", "space"}, "other"),
      Token("trailing-space", 65, {"lower-hex", "space"}, "other"),
      Token("embedded-space64", 64, {"lower-hex", "space"}, "other"),
      Token("tab-padded", 65, {"lower-hex", "tab"}, "other"),
      Token("semicolon-joined", 129, {"lower-hex", "semicolon"}, "other") }

Headers ==
    {[name |-> "none", values |-> <<>>]} \cup
    [name : {"canonical", "lowercase"},
     values : {<<x>> : x \in Tokens} \cup {<<x, y>> : x \in Tokens, y \in Tokens}]

Requests ==
    UNION {[endpoint : {endpoint}, target : Targets(endpoint),
            header : Headers, allowlist : SUBSET Digests] : endpoint \in {Create, Lookup}}

VARIABLES request, progress, response, scenario
vars == <<request, progress, response, scenario>>

InitProgress ==
    [phase |-> "pending", admitted |-> FALSE, binding |-> FALSE, handler |-> FALSE,
     reads |-> 0, rows |-> 0, sequence |-> 0]

Reply(status, challenges, body, contentType, authDiagnostic) ==
    [status |-> status, challenges |-> challenges, body |-> body,
     contentType |-> contentType, authDiagnostic |-> authDiagnostic]

NoReply == Reply(0, <<>>, "unobserved", "unobserved", "unobserved")
DenialReply == Reply(401, <<"ApiKey">>, "empty", "absent", "absent")
\* The model specifies endpoint status and the absence of an authentication
\* challenge. Endpoint body formatting remains an HTTP integration obligation.
EndpointReply(status) == Reply(status, <<>>, "unobserved", "unobserved", "unobserved")

ApprovedProfiles == [
    valid |-> <<KeyA>>,
    missing |-> <<>>,
    unrecognized |-> <<OtherKey>>,
    empty |-> <<Empty>>,
    whitespace |-> <<Space>>,
    malformed |-> <<Malformed>>,
    duplicate |-> <<KeyA, OtherKey>>,
    commaJoined |-> <<CommaJoined>>
]

Label(id) ==
    IF id = "commaJoined" THEN "comma-joined" ELSE id

\* Projection only. These names never participate in admission or effect guards.
Projection(r, p, reply) ==
    LET profiles == {id \in DOMAIN ApprovedProfiles : ApprovedProfiles[id] = r.header.values}
    IN IF p.phase = "completed" /\ r.allowlist = {"a"} /\
          r.header.name /= "canonical" /\
          r.target = (IF r.endpoint = Create THEN "valid" ELSE "present") /\
          profiles /= {}
       THEN LET id == CHOOSE selected \in profiles : TRUE
            IN <<r.endpoint, Label(id), reply.status, p.handler, p.rows > 0>>
       ELSE <<>>

Init ==
    /\ request \in Requests
    /\ progress = InitProgress
    /\ response = NoReply
    /\ scenario = <<>>

LowerHex(token) ==
    token.width = 64 /\ token.kinds = {"lower-hex"}

\* Both named header spellings resolve to the same logical header. The other
\* name is an absence sentinel, not a third spelling sent over HTTP.
Allows(r) ==
    IF Len(r.header.values) = 1
    THEN LET token == r.header.values[1]
         IN LowerHex(token) /\ token.digest \in r.allowlist
    ELSE FALSE

Step(next, reply) ==
    /\ progress' = next
    /\ response' = reply
    /\ scenario' = Projection(request, next, reply)
    /\ UNCHANGED request

Decide ==
    /\ progress.phase = "pending"
    /\ IF Allows(request)
       THEN Step([progress EXCEPT !.phase = "authorized", !.admitted = TRUE], NoReply)
       ELSE Step([progress EXCEPT !.phase = "completed"], DenialReply)

Bind ==
    /\ progress.phase = "authorized"
    /\ IF request.endpoint = Create /\ request.target = "invalid"
       THEN Step([progress EXCEPT !.phase = "completed", !.binding = TRUE], EndpointReply(400))
       ELSE Step([progress EXCEPT !.phase = "bound", !.binding = TRUE], NoReply)

Execute ==
    /\ progress.phase = "bound"
    /\ IF request.endpoint = Lookup
       THEN Step([progress EXCEPT !.phase = "executed", !.handler = TRUE, !.binding = FALSE, !.reads = 1], NoReply)
       ELSE Step([progress EXCEPT !.phase = "executed", !.handler = TRUE,
                                  !.rows = 1, !.sequence = 1], NoReply)

Finish ==
    /\ progress.phase = "executed"
    /\ LET status == IF request.endpoint = Create THEN 201
                     ELSE IF request.target = "present" THEN 200 ELSE 404
       IN Step([progress EXCEPT !.phase = "completed"], EndpointReply(status))

Advance == Decide \/ Bind \/ Execute \/ Finish
StayCompleted == progress.phase = "completed" /\ UNCHANGED vars
Next == Advance \/ StayCompleted
Spec == Init /\ [][Next]_vars /\ WF_vars(Advance)

\* The contract enumerates exact accepted singleton values by configured
\* identity. It does not use Allows, token digest fields, or a phase guard.
ExpectedCredentials(r) ==
    (IF "a" \in r.allowlist THEN {<<KeyA>>} ELSE {}) \cup
    (IF "b" \in r.allowlist THEN {<<KeyB>>} ELSE {})
ExpectedAdmission(r) == r.header.values \in ExpectedCredentials(r)

ExpectedLookup == ExpectedAdmission(request) /\ request.endpoint = Lookup
ExpectedCreate == ExpectedAdmission(request) /\ request.endpoint = Create /\ request.target = "valid"

TypeOK ==
    /\ request.endpoint \in {Create, Lookup}
    /\ request.target \in Targets(request.endpoint)
    /\ request.header.name \in {"none", "canonical", "lowercase"}
    /\ Len(request.header.values) \in 0..2
    /\ ((request.header.name = "none") <=> (Len(request.header.values) = 0))
    /\ request.allowlist \subseteq Digests
    /\ progress.phase \in {"pending", "authorized", "bound", "executed", "completed"}
    /\ progress.admitted \in BOOLEAN /\ progress.binding \in BOOLEAN /\ progress.handler \in BOOLEAN
    /\ progress.reads \in Nat /\ progress.rows \in Nat /\ progress.sequence \in Nat
    /\ response.status \in Nat
    /\ \A item \in DOMAIN response.challenges : response.challenges[item] \in STRING
    /\ response.body \in {"empty", "nonempty", "unobserved"}
    /\ response.contentType \in {"absent", "present", "unobserved"}
    /\ response.authDiagnostic \in {"absent", "present", "unobserved"}

AdmissionMatchesContract ==
    progress.phase /= "pending" => (progress.admitted <=> ExpectedAdmission(request))

DeniedRequestsAreIsolated ==
    ~ExpectedAdmission(request) =>
        /\ ~progress.binding
        /\ ~progress.handler
        /\ progress.reads = 0
        /\ progress.rows = 0
        /\ progress.sequence = 0

ChallengeMatchesContract ==
    (progress.phase = "completed" /\ ~ExpectedAdmission(request)) =>
        /\ response.status = 401
        /\ response.challenges = <<"ApiKey">>
        /\ response.body = "empty"
        /\ response.contentType = "absent"
        /\ response.authDiagnostic = "absent"

PipelineOrder ==
    /\ (progress.binding => progress.admitted)
    /\ (progress.handler => (progress.binding /\ progress.admitted))
    /\ ((progress.reads + progress.rows + progress.sequence > 0) => progress.handler)

ProtectedEffectsMatchContract ==
    /\ progress.reads = (IF ExpectedLookup /\ progress.handler THEN 1 ELSE 0)
    /\ progress.rows = (IF ExpectedCreate /\ progress.handler THEN 1 ELSE 0)
    /\ progress.sequence = (IF ExpectedCreate /\ progress.handler THEN 1 ELSE 0)

AuthorizedCompletionMatchesContract ==
    (progress.phase = "completed" /\ ExpectedAdmission(request)) =>
        /\ progress.binding
        /\ response.challenges = <<>>
        /\ CASE ExpectedCreate -> progress.handler /\ response.status = 201
             [] request.endpoint = Create -> ~progress.handler /\ response.status = 400
             [] request.target = "present" -> progress.handler /\ response.status = 200
             [] OTHER -> progress.handler /\ response.status = 404

EventuallyCompleted == <>(progress.phase = "completed")
=============================================================================
