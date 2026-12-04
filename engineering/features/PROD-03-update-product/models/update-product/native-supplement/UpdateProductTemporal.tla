----------------------------- MODULE UpdateProduct -----------------------------

EXTENDS Integers, Sequences, FiniteSets, TLC, Apalache, Variants

(*
  @type: (() => Set(Int));
*)
actors == { 1, 2 }

(*
  @type: (() => Set(Int));
*)
products == { 1, 2 }

(*
  @type: (() => Set(Str));
*)
tokenKinds ==
  { "strong", "weak", "missing", "malformed", "wildcard", "foreign", "stale" }

(*
  @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
*)
emptyRequest ==
  [stage |-> "idle",
    allowed |-> FALSE,
    valid |-> FALSE,
    target |-> 0,
    token |-> "",
    presented |-> 0,
    observed |-> 0,
    atWrite |-> 0,
    status |-> 0]

(*
  @type: (({ allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool }, Int) => Int);
*)
admitStatus(r_252, version_252) ==
  IF ~(r_252["allowed"])
  THEN 401
  ELSE IF ~(r_252["valid"])
  THEN 400
  ELSE IF version_252 = 0
  THEN 404
  ELSE IF r_252["token"] = "missing"
  THEN 428
  ELSE IF r_252["token"] = "malformed" \/ r_252["token"] = "wildcard"
  THEN 400
  ELSE IF r_252["token"] /= "strong" \/ r_252["presented"] /= version_252
  THEN 412
  ELSE 0

(*
  @type: (({ id: Int, name: Int, price: Int, version: Int }, Int) => { id: Int, name: Int, price: Int, version: Int });
*)
nextRow(row_349, actor_349) ==
  [
    [
      [ row_349 EXCEPT !["name"] = actor_349 ] EXCEPT
        !["price"] = actor_349 * 10
    ] EXCEPT
      !["version"] = row_349["version"] + 1
  ]

(*
  @type: ((Int) => { id: Int, name: Int, price: Int, version: Int });
*)
newRow(id_80) == [id |-> id_80, name |-> 0, price |-> 0, version |-> 1]

VARIABLE
  (*
    @type: { requests: (Int -> { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool }), rows: (Int -> { id: Int, name: Int, price: Int, version: Int }) };
  *)
  s

(*
  @type: (() => Set(Int));
*)
targets == products \union {3}

(*
  @type: (() => Bool);
*)
init ==
  s
    = [rows |-> [ id_88 \in products |-> newRow(id_88) ],
      requests |-> [ id__94 \in actors |-> emptyRequest ]]

(*
  @type: (() => Bool);
*)
allDone == \A a_551 \in actors: s["requests"][a_551]["stage"] = "done"

(*
  @type: (() => Bool);
*)
StatusContract ==
  \A a_1011 \in actors:
    LET (*
      @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
    *)
    r == s["requests"][a_1011]
    IN
    ((r)["stage"] = "done" /\ (r)["atWrite"] = 0) /\ (r)["status"] /= 500
      => (((r)["allowed"] /\ (r)["valid"]) /\ (r)["observed"] = 0
          => (r)["status"] = 404)
        /\ ((((r)["allowed"] /\ (r)["valid"]) /\ (r)["observed"] > 0)
          /\ (r)["token"] = "missing"
          => (r)["status"] = 428)
        /\ ((((r)["allowed"] /\ (r)["valid"]) /\ (r)["observed"] > 0)
          /\ (r)["token"] \in { "malformed", "wildcard" }
          => (r)["status"] = 400)
        /\ ((((r)["allowed"] /\ (r)["valid"]) /\ (r)["observed"] > 0)
          /\ ((r)["token"] \in { "weak", "foreign", "stale" }
            \/ ((r)["token"] = "strong" /\ (r)["presented"] /= (r)["observed"]))
          => (r)["status"] = 412)

(*
  @type: ((Int) => Bool);
*)
failWrite(actor_522) ==
  LET (*
    @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
  *)
  r == s["requests"][actor_522]
  IN
  (r)["stage"] = "admitted"
    /\ s'
      := [
        s EXCEPT
          !["requests"] =
            [
              s["requests"] EXCEPT
                ![actor_522] =
                  [
                    [ (r) EXCEPT !["stage"] = "done" ] EXCEPT
                      !["status"] = 500
                  ]
            ]
      ]

(*
  @type: (() => Bool);
*)
DeniedIsolation ==
  \A a_599 \in actors:
    LET (*
      @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
    *)
    r == s["requests"][a_599]
    IN
    ~((r)["allowed"])
      => ((r)["observed"] = 0 /\ (r)["stage"] /= "admitted")
        /\ ((r)["stage"] = "done" => (r)["status"] = 401)

(*
  @type: (() => Bool);
*)
InvalidIsolation ==
  \A a_643 \in actors:
    LET (*
      @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
    *)
    r == s["requests"][a_643]
    IN
    (r)["allowed"] /\ ~((r)["valid"])
      => ((r)["observed"] = 0 /\ (r)["stage"] /= "admitted")
        /\ ((r)["stage"] = "done" => (r)["status"] = 400)

(*
  @type: (() => Bool);
*)
EligibleAdmission ==
  \A a_692 \in actors:
    LET (*
      @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
    *)
    r == s["requests"][a_692]
    IN
    ((r)["stage"] = "admitted" \/ (r)["atWrite"] > 0) \/ (r)["status"] = 500
      => ((r)["token"] = "strong" /\ (r)["presented"] = (r)["observed"])
        /\ (r)["observed"] > 0

(*
  @type: (() => Bool);
*)
StaleProtection ==
  \A a_723 \in actors:
    LET (*
      @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
    *)
    r == s["requests"][a_723]
    IN
    (r)["status"] = 204
      => (r)["presented"] = (r)["atWrite"] /\ (r)["atWrite"] > 0

(*
  @type: (() => Bool);
*)
SingleConsumption ==
  \A a_777 \in actors:
    \A b_775 \in actors:
      LET (*
        @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
      *)
      left == s["requests"][a_777]
      IN
      LET (*
        @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
      *)
      right == s["requests"][b_775]
      IN
      ((a_777 /= b_775 /\ (left)["status"] = 204) /\ (right)["status"] = 204)
        /\ (left)["target"] = (right)["target"]
        => (left)["presented"] /= (right)["presented"]

(*
  @type: ((Int) => Bool);
*)
commit(actor_423) ==
  LET (*
    @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
  *)
  r == s["requests"][actor_423]
  IN
  LET (*
    @type: (() => { id: Int, name: Int, price: Int, version: Int });
  *)
  row ==
    IF (r)["target"] \in products THEN s["rows"][(r)["target"]] ELSE newRow(0)
  IN
  (r)["stage"] = "admitted"
    /\ (row)["version"] = (r)["observed"]
    /\ s'
      := [rows |->
          [ s["rows"] EXCEPT ![(r)["target"]] = nextRow((row), actor_423) ],
        requests |->
          [
            s["requests"] EXCEPT
              ![actor_423] =
                [
                  [
                    [ (r) EXCEPT !["stage"] = "done" ] EXCEPT
                      !["atWrite"] = (row)["version"]
                  ] EXCEPT
                    !["status"] = 204
                ]
          ]]

(*
  @type: ((Int) => Bool);
*)
conflict(actor_487) ==
  LET (*
    @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
  *)
  r == s["requests"][actor_487]
  IN
  LET (*
    @type: (() => { id: Int, name: Int, price: Int, version: Int });
  *)
  row ==
    IF (r)["target"] \in products THEN s["rows"][(r)["target"]] ELSE newRow(0)
  IN
  (r)["stage"] = "admitted"
    /\ (row)["version"] /= (r)["observed"]
    /\ s'
      := [
        s EXCEPT
          !["requests"] =
            [
              s["requests"] EXCEPT
                ![actor_487] =
                  [
                    [
                      [ (r) EXCEPT !["stage"] = "done" ] EXCEPT
                        !["atWrite"] = (row)["version"]
                    ] EXCEPT
                      !["status"] = 412
                  ]
            ]
      ]

(*
  @type: (() => Bool);
*)
AtomicSnapshot ==
  \A id_867 \in products:
    LET (*
      @type: (() => Set(Int));
    *)
    committed ==
      {
        a_802 \in actors:
          LET (*
            @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
          *)
          r == s["requests"][a_802]
          IN
          (r)["status"] = 204 /\ (r)["target"] = id_867
      }
    IN
    LET (*
      @type: (() => { id: Int, name: Int, price: Int, version: Int });
    *)
    row == s["rows"][id_867]
    IN
    (row)["id"] = id_867
      /\ (row)["version"] = 1 + Cardinality((committed))
      /\ (IF Cardinality((committed)) = 0
      THEN row = newRow(id_867)
      ELSE \E a_861 \in committed:
        (s["requests"][a_861]["atWrite"] + 1 = (row)["version"]
            /\ (row)["name"] = a_861)
          /\ (row)["price"] = a_861 * 10)

(*
  @type: ((Int) => Bool);
*)
admit(actor_326) ==
  LET (*
    @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
  *)
  r == s["requests"][actor_326]
  IN
  LET (*
    @type: (() => Int);
  *)
  version ==
    IF ((r)["allowed"] /\ (r)["valid"]) /\ (r)["target"] \in products
    THEN s["rows"][(r)["target"]]["version"]
    ELSE 0
  IN
  LET (*@type: (() => Int); *) code == admitStatus((r), (version)) IN
  (r)["stage"] = "received"
    /\ s'
      := [
        s EXCEPT
          !["requests"] =
            [
              s["requests"] EXCEPT
                ![actor_326] =
                  [
                    [
                      [
                        (r) EXCEPT
                          !["stage"] = IF code = 0 THEN "admitted" ELSE "done"
                      ] EXCEPT
                        !["observed"] = version
                    ] EXCEPT
                      !["status"] = code
                  ]
            ]
      ]

(*
  @type: (() => Bool);
*)
NoPendingDeadlock ==
  allDone
    \/ (\E a_1047 \in actors:
      LET (*
        @type: (() => { allowed: Bool, atWrite: Int, observed: Int, presented: Int, stage: Str, status: Int, target: Int, token: Str, valid: Bool });
      *)
      r == s["requests"][a_1047]
      IN
      ((r)["stage"] = "idle" \/ (r)["stage"] = "received")
        \/ ((r)["stage"] = "admitted" /\ (r)["target"] \in products))

(*
  @type: ((Int) => Bool);
*)
submit(actor_194) ==
  \E allowed \in { FALSE, TRUE }:
    \E valid \in { FALSE, TRUE }:
      \E target \in targets:
        \E token \in tokenKinds:
          LET (*
            @type: (() => Int);
          *)
          presented ==
            IF target \in products /\ token = "strong"
            THEN s["rows"][target]["version"]
            ELSE 0
          IN
          s["requests"][actor_194]["stage"] = "idle"
            /\ ((allowed /\ valid)
              \/ (target /= 2 /\ token \in { "strong", "malformed" }))
            /\ s'
              := [
                s EXCEPT
                  !["requests"] =
                    [
                      s["requests"] EXCEPT
                        ![actor_194] =
                          [
                            [
                              [
                                [
                                  [
                                    [
                                      (emptyRequest) EXCEPT
                                        !["stage"] = "received"
                                    ] EXCEPT
                                      !["allowed"] = allowed
                                  ] EXCEPT
                                    !["valid"] = valid
                                ] EXCEPT
                                  !["target"] = target
                              ] EXCEPT
                                !["token"] = token
                            ] EXCEPT
                              !["presented"] = presented
                          ]
                    ]
              ]

(*
  @type: (() => Bool);
*)
q_init == init

(*
  @type: (() => Bool);
*)
Safety ==
  DeniedIsolation
    /\ InvalidIsolation
    /\ EligibleAdmission
    /\ StaleProtection
    /\ SingleConsumption
    /\ AtomicSnapshot
    /\ StatusContract
    /\ NoPendingDeadlock

(*
  @type: (() => Bool);
*)
work ==
  \E actor \in actors:
    submit(actor)
      \/ admit(actor)
      \/ commit(actor)
      \/ conflict(actor)
      \/ failWrite(actor)

(*
  @type: (() => Bool);
*)
EventuallyTerminal == WF_({s})(work) => <>allDone

(*
  @type: (() => Bool);
*)
step == work \/ (allDone /\ s' := s)

(*
  @type: (() => Bool);
*)
q_step == step

(*
  @type: (() => Bool);
*)
q_temporalProps == EventuallyTerminal

================================================================================
