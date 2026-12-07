export const title = "PROD-04 - One product update, two outbox workers";

export function state(v) {
  if (v.done.includes(1)) return "Event marked published";
  if (v.version === 0) {
    if (v.prepared === 1) return "Product update prepared";
    if (v.requests[1].stage === "rolledBack") return "Update rolled back";
    if (v.requests[1].stage === "denied") return "Update rejected";
    return "No committed update";
  }

  const worker = v.owner[1];
  if (worker === 0) return v.eligible.includes(1) ? "Event ready to claim" : "Waiting to retry";

  const otherWorker = worker === 1 ? 2 : 1;
  const phase = v.work[worker].phase;
  if (v.work[otherWorker].phase === "confirmed") {
    return phase === "confirmed" ? "Both workers received confirmation" : "Former worker received confirmation";
  }
  if (phase === "confirmed") return "Current worker received confirmation";
  if (v.eligible.includes(1)) return "Lease expired or event ready to reclaim";
  if (phase === "idle") return "Worker stopped or settlement failed";
  return "Event claimed";
}

export function step(action, from, to) {
  const before = state(from);
  const after = state(to);
  if (before === after) return "Changes within this state";
  if (after === "Event marked published") return "Current worker records confirmation";
  if (after === "Waiting to retry") return "Current worker schedules retry";
  if (from.version === 0 && to.version === 1) return "Commit product and event together";
  if (!from.eligible.includes(1) && to.eligible.includes(1)) return "Database clock reaches eligibility";

  const worker = to.owner[1];
  if (worker && from.work[worker].phase === "idle" && to.work[worker].phase === "claimed") {
    return from.owner[1] !== 0 && from.owner[1] !== worker ? "Another worker takes the lease" : "A worker takes the lease";
  }

  for (const w of [1, 2]) {
    if (from.work[w].phase !== "confirmed" && to.work[w].phase === "confirmed") {
      return w === worker ? "Publisher confirms current attempt" : "Publisher confirms former attempt";
    }
    if (from.work[w].phase !== "idle" && to.work[w].phase === "idle" && w !== from.owner[1]) {
      return "Former attempt ends without changing the outbox";
    }
  }

  return {
    "Product update prepared": "Prepare conditional write",
    "Update rejected": "Reject request",
    "Update rolled back": "Roll back transaction",
    "Worker stopped or settlement failed": "Current attempt ends before durable settlement",
    "Former worker received confirmation": "Current attempt ends before durable settlement",
  }[after] ?? action;
}
