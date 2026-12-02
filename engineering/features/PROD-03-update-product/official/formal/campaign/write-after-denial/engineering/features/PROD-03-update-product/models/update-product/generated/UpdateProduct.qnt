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
