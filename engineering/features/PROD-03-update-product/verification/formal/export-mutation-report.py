"""Project exact raw mutation runs into the installed mutation-report schema."""

import hashlib
import json
from pathlib import Path
import sys


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def export(root, run_path, plan_path):
    run = load(root / run_path)
    plan = load(root / plan_path)
    obligations = {item["id"]: item for item in plan["mutations"]}
    if set(obligations) != {item["id"] for item in run["results"]}:
        raise ValueError("Mutation plan and executed IDs differ")
    for path, sha256 in run["inputs"].items():
        if digest(root / path) != sha256:
            raise ValueError(f"Stale evidence input {path}")

    baseline = run_path.parent.parent / "safety.log"
    if b"No violation found" not in (root / baseline).read_bytes():
        raise ValueError("Missing passing baseline")
    artifacts = {
        path.as_posix(): digest(root / path) for path in (run_path, baseline)
    }
    mutations = []
    for case in run["results"]:
        path = root / case["log"]
        if digest(path) != case["logSha256"]:
            raise ValueError(f"Stale mutation log: {case['id']}")
        artifacts[case["log"]] = case["logSha256"]
        status = case["classification"]
        detected = status == "detected"
        mutations.append({
            "id": case["id"],
            "obligation": obligations[case["id"]],
            "status": "surviving" if status == "survived" else status,
            "reason": None if detected else "Inspect the raw run and its checker log.",
            "mutantHash": case["mutantMarkdownSha256"],
            "resultPath": run_path.as_posix(),
            "counterexample": case["log"] if detected else None,
            "violation": "safety" if detected else None,
            "violatedProperty": case["detector"] if detected else None,
        })
    return {
        "schemaVersion": 1,
        "inputs": run["inputs"],
        "artifacts": artifacts,
        "originalPreserved": True,
        "obligationStatus": "passed" if all(item["status"] == "detected" for item in mutations) else "failed",
        "policyStatus": "pending",
        "diagnostic": "Projected from isolated raw Quint TLC runs after the installed runner rejected the policy v1 schema.",
        "baseline": {"outcome": "passed", "resultPath": baseline.as_posix()},
        "mutations": mutations,
    }


if __name__ == "__main__":
    project, raw_run, plan, output = map(Path, sys.argv[1:])
    report = export(project, raw_run, plan)
    (project / output).write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8", newline="\n")
