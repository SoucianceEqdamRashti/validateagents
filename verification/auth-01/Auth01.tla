------------------------------- MODULE Auth01 -------------------------------
EXTENDS Integers

Endpoints == {"create-product", "get-product"}
CredentialCases == {"valid", "missing", "unrecognized", "empty", "whitespace",
                    "malformed", "duplicate", "comma-joined"}

\* scenario = <<endpoint, credential case, HTTP status, reaches handler, creates product>>
VARIABLE scenario

Init ==
    \E endpoint \in Endpoints, credential \in CredentialCases:
        scenario = <<endpoint, credential, 0, FALSE, FALSE>>

Decide ==
    /\ scenario[3] = 0
    /\ LET endpoint == scenario[1]
           credential == scenario[2]
           allowed == credential = "valid"
           createsProduct == allowed /\ endpoint = "create-product"
           status == IF allowed THEN (IF createsProduct THEN 201 ELSE 200) ELSE 401
       IN scenario' = <<endpoint, credential, status, allowed, createsProduct>>

Spec == Init /\ [][Decide]_scenario /\ WF_scenario(Decide)

NonValidCredentialsAreDenied ==
    scenario[2] /= "valid"
        => (scenario[3] \in {0, 401} /\ ~scenario[4] /\ ~scenario[5])

ValidCredentialsReachEndpoint ==
    (scenario[2] = "valid" /\ scenario[3] /= 0)
        => (scenario[4] /\ scenario[3] = (IF scenario[1] = "create-product" THEN 201 ELSE 200))

ProtectedWriteMatchesAuthorizedCreate ==
    scenario[5] = (scenario[1] = "create-product" /\ scenario[2] = "valid" /\ scenario[3] = 201 /\ scenario[4])

EventuallyDecided == <>(scenario[3] /= 0)
=============================================================================
