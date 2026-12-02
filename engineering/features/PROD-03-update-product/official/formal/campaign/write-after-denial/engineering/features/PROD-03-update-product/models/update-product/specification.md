# Update Product transition model

## Purpose, scope and boundaries

Check the protected PUT lifecycle and the PostgreSQL compare-and-swap boundary with two competing requests. The existing AUTH model owns the concrete abstract credential policy. This model takes its authorized or denied outcome as an input partition.

## Requirement and property intent traceability

| Requirement | Property intent | Model property |
| --- | --- | --- |
| `PROD-03-ISOLATION` | `PROD-03-ISOLATION-PI1` | DeniedIsolation |
| `PROD-03-VALIDATION` | `PROD-03-VALIDATION-PI1` | InvalidIsolation |
| `PROD-03-PRECONDITION` | `PROD-03-PRECONDITION-PI1` | EligibleAdmission |
| `PROD-03-CONFLICT` | `PROD-03-CONFLICT-PI1` | StaleProtection |
| `PROD-03-VERSION` | `PROD-03-VERSION-PI1` | SingleConsumption |
| `PROD-03-COMMIT` | `PROD-03-COMMIT-PI1` | AtomicSnapshot |

StatusContract checks the expected response at admission or write completion. NoPendingDeadlock checks work remains enabled until both submitted requests are terminal. The topology also permits checking a progress corollary if the backend supports weak fairness and temporal implication.

## Actors and state ownership

Each request owns a credential outcome, validation outcome, target, version condition, proposed name and price, observed version, and terminal response. The database owns the two existing rows and their versions. The audit fields record the observed version at the admission and mutation boundaries. They provide ghost observations for safety properties and have no counterpart in the durable schema.

## State and initialization

There are two initially versioned rows with distinct identities and identical starting values. Requests start idle. Inputs are chosen as requests arrive; the branch selecting a matching token uses the row version then visible to that caller. A second request can submit before or after a first commit.

## Actions, guards and transitions

Submit chooses the input partition. Admit checks credentials, binding validity, target existence and precondition in that order. A successful admission stores the observed version. Commit compares that version with the row at the write boundary. A change to that row before the compare moves the request to conflict. A pre-commit database failure is a terminal outcome with no row changes. Idle is enabled only after both requests are terminal.

## Atomicity boundaries

Only Commit updates durable rows. It changes both mutable fields and consumes one version in a single transition. Rejected, stale and failed writes leave both rows untouched. The route chooses the row identity independently of body fields. Read consistency of the GET projections is checked at the implementation level.

## Safety invariants

The audit properties independently compare actual state to input facts, the recorded version at each boundary, and the effects implied by every completed request. SingleConsumption rejects duplicate consumption of one row-version pair. AtomicSnapshot reconciles row values and versions to the commit ledger, which also detects unrecorded writes, broken identity and partial updates.

## Liveness properties

NoPendingDeadlock checks that terminal quiescence is the only idle condition under this transition definition. Every non-idle step advances one bounded request stage. Conditional progress is completion of two submitted requests under weak fairness of enabled work. This is a finite-model corollary and adds no API latency requirement.

## Fairness assumptions

Steps representing database success, a detected conflict or pre-commit failure eventually occur if pending continuously. There is no scheduling guarantee on actual HTTP requests or PostgreSQL. Submit is enabled for both bounded actor slots; under the model fairness assumption both slots are eventually used.

## Failure and recovery

A failure before the database commit returns an abstract 500 and changes nothing. A network failure after a commit cannot invalidate the commit and is outside this model. A subsequent GET disambiguates the outcome. The model excludes driver retries.

## Concurrency scenarios

Two requests can capture the same version and pass admission before either runs its conditional write. One commits and the other observes conflict or pre-commit failure. When the second caller obtains the later version, both can commit. Independent rows can each commit from version 1 without crossing request-local observations.

## Abstractions and bounds

Two actors, two existing rows, one absent route ID, at most one update per actor, versions 1 to 3, independently partitioned credentials and valid data. Model token kinds are strong, weak, missing, malformed, wildcard, foreign and stale. Authorized, valid inputs span all targets and token classes. Rejected credentials or bodies retain existing/absent targets and strong/malformed preconditions as representatives of error precedence. Conditional tokens are classified by their effective strongest candidate; list syntax and validation boundaries require direct tests. Proposed payloads are distinct by actor. Same-value replacement is subsumed by unconditional version consumption and needs direct testing.

## Implementation observables

Map isolation to HTTP 401 and the Products SQL command observer. Map status partitions to HTTP response codes. Map concurrency to a shared initial ETag, a barrier before PostgreSQL writes and a fresh GET for the winner's state. Map field and version coherence to the GET row snapshot and ETag, and test the sequence and other rows with an independent connection.

## Known limitations

No concrete HTTP parsing, malformed credentials, body field validation mechanics, locks, timeout, provider behavior, database DDL, cache or restart behavior. This model does not verify the implementation. Validation of the separate AUTH model remains owned by AUTH-01. The bounded database failure represents an abort before commit whether precondition failure could otherwise have been observed.

## Executable formal source

```quint UpdateProduct.qnt =
module UpdateProduct {
  type Row = { id: int, name: int, price: int, version: int }
  type Request = {
    stage: str, allowed: bool, valid: bool, target: int, token: str,
    presented: int, observed: int, atWrite: int, status: int
  }
  type State = { rows: int -> Row, requests: int -> Request }

  pure val actors = Set(1, 2)
  pure val products = Set(1, 2)
  pure val targets = products.union(Set(3))
  pure val tokenKinds = Set("strong", "weak", "missing", "malformed", "wildcard", "foreign", "stale")
  pure val emptyRequest = {
    stage: "idle", allowed: false, valid: false, target: 0, token: "",
    presented: 0, observed: 0, atWrite: 0, status: 0
  }
  pure def newRow(id: int): Row = { id: id, name: 0, price: 0, version: 1 }

  var s: State

  action init = s' = {
    rows: products.mapBy(id => newRow(id)),
    requests: actors.mapBy(_ => emptyRequest)
  }

  action submit(actor: int): bool = {
    nondet allowed = Set(false, true).oneOf()
    nondet valid = Set(false, true).oneOf()
    nondet target = targets.oneOf()
    nondet token = tokenKinds.oneOf()
    val presented = if (products.contains(target) and token == "strong") s.rows.get(target).version else 0
    all {
      s.requests.get(actor).stage == "idle",
      ((allowed and valid) or
        (target != 2 and Set("strong", "malformed").contains(token))),
      s' = { ...s, requests: s.requests.set(actor, {
        ...emptyRequest, stage: "received", allowed: allowed, valid: valid,
        target: target, token: token, presented: presented
      }) }
    }
  }

  pure def admitStatus(r: Request, version: int): int =
    if (not(r.allowed)) 401
    else if (not(r.valid)) 400
    else if (version == 0) 404
    else if (r.token == "missing") 428
    else if (r.token == "malformed" or r.token == "wildcard") 400
    else if (r.token != "strong" or r.presented != version) 412
    else 0

  action admit(actor: int): bool = {
    val r = s.requests.get(actor)
    val version = if (r.allowed and r.valid and products.contains(r.target)) s.rows.get(r.target).version else 0
    val code = admitStatus(r, version)
    all {
      r.stage == "received",
      s' = { ...s, rows: if (code == 401) s.rows.set(1, nextRow(s.rows.get(1), actor)) else s.rows, requests: s.requests.set(actor, {
        ...r, stage: if (code == 0) "admitted" else "done",
        observed: version, status: code
      }) }
    }
  }

  pure def nextRow(row: Row, actor: int): Row = {
    ...row, name: actor, price: actor * 10, version: row.version + 1
  }

  action commit(actor: int): bool = {
    val r = s.requests.get(actor)
    val row = if (products.contains(r.target)) s.rows.get(r.target) else newRow(0)
    all {
      r.stage == "admitted",
      row.version == r.observed,
      s' = {
        rows: s.rows.set(r.target, nextRow(row, actor)),
        requests: s.requests.set(actor, { ...r, stage: "done", atWrite: row.version, status: 204 })
      }
    }
  }

  action conflict(actor: int): bool = {
    val r = s.requests.get(actor)
    val row = if (products.contains(r.target)) s.rows.get(r.target) else newRow(0)
    all {
      r.stage == "admitted",
      row.version != r.observed,
      s' = { ...s, requests: s.requests.set(actor, {
        ...r, stage: "done", atWrite: row.version, status: 412
      }) }
    }
  }

  action failWrite(actor: int): bool = {
    val r = s.requests.get(actor)
    all {
      r.stage == "admitted",
      s' = { ...s, requests: s.requests.set(actor, { ...r, stage: "done", status: 500 }) }
    }
  }

  action work = {
    nondet actor = actors.oneOf()
    any { submit(actor), admit(actor), commit(actor), conflict(actor), failWrite(actor) }
  }
  val allDone = actors.forall(a => s.requests.get(a).stage == "done")
  action step = any { work, all { allDone, s' = s } }

  val DeniedIsolation = actors.forall(a => {
    val r = s.requests.get(a)
    not(r.allowed) implies (r.observed == 0 and r.stage != "admitted" and (r.stage == "done" implies r.status == 401))
  })
  val InvalidIsolation = actors.forall(a => {
    val r = s.requests.get(a)
    (r.allowed and not(r.valid)) implies (r.observed == 0 and r.stage != "admitted" and (r.stage == "done" implies r.status == 400))
  })
  val EligibleAdmission = actors.forall(a => {
    val r = s.requests.get(a)
    (r.stage == "admitted" or r.atWrite > 0 or r.status == 500) implies
      (r.token == "strong" and r.presented == r.observed and r.observed > 0)
  })
  val StaleProtection = actors.forall(a => {
    val r = s.requests.get(a)
    r.status == 204 implies (r.presented == r.atWrite and r.atWrite > 0)
  })
  val SingleConsumption = actors.forall(a => actors.forall(b => {
    val left = s.requests.get(a)
    val right = s.requests.get(b)
    (a != b and left.status == 204 and right.status == 204 and left.target == right.target)
      implies left.presented != right.presented
  }))
  val AtomicSnapshot = products.forall(id => {
    val committed = actors.filter(a => {
      val r = s.requests.get(a)
      r.status == 204 and r.target == id
    })
    val row = s.rows.get(id)
    and {
      row.id == id,
      row.version == 1 + committed.size(),
      if (committed.size() == 0) row == newRow(id)
      else committed.exists(a =>
        s.requests.get(a).atWrite + 1 == row.version and row.name == a and row.price == a * 10)
    }
  })
  val StatusContract = actors.forall(a => {
    val r = s.requests.get(a)
    (r.stage == "done" and r.atWrite == 0 and r.status != 500) implies and {
      (r.allowed and r.valid and r.observed == 0) implies r.status == 404,
      (r.allowed and r.valid and r.observed > 0 and r.token == "missing") implies r.status == 428,
      (r.allowed and r.valid and r.observed > 0 and Set("malformed", "wildcard").contains(r.token)) implies r.status == 400,
      (r.allowed and r.valid and r.observed > 0 and
        (Set("weak", "foreign", "stale").contains(r.token) or
          (r.token == "strong" and r.presented != r.observed))) implies r.status == 412
    }
  })
  val NoPendingDeadlock = allDone or actors.exists(a => {
    val r = s.requests.get(a)
    r.stage == "idle" or r.stage == "received" or
      (r.stage == "admitted" and products.contains(r.target))
  })
  val Safety = and {
    DeniedIsolation, InvalidIsolation, EligibleAdmission, StaleProtection,
    SingleConsumption, AtomicSnapshot, StatusContract, NoPendingDeadlock
  }
  temporal EventuallyTerminal = work.weakFair(Set(s)).implies(eventually(allDone))
}
```
