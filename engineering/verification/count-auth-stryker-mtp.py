"""Validate exact xUnit terminal counts in a stock Stryker 5.2 MTP trace."""

import argparse
import hashlib
import json
import re
from collections import Counter
from pathlib import Path, PurePosixPath


AUTH_FILES = {"ApiKeyAuthentication.cs", "ApiKeyAuthenticationHandler.cs"}
LOG_EVENT = re.compile(r"(?m)^[.A-Z ]*\[\d{2}:\d{2}:\d{2} [A-Z]{3}\] ")
MESSAGES = re.compile(r"Messages for (\d+): [^\n]+:\s*\n")
TERMINAL = re.compile(r"(?m)^State: (passed|failed|skipped|error|timed-out|cancelled)")
ACTIVE = re.compile(r"Testing mutant\(s\) \[(\d+)\] with active mutation ID: (\d+)\b")
INCOMPLETE = ("discarding crashed server", "Test run RPC call timed out",
              "A test host crashed during this run", "No test result reported")


def terminal_results(record):
    rows = {}
    previous = 0
    for result in TERMINAL.finditer(record):
        name = record[previous:result.start()].strip()
        if not name or "\n" in name or name in rows:
            raise ValueError(f"Invalid or duplicate xUnit result: {name!r}")
        rows[name] = result[1]
        previous = result.end()
    remaining = record[previous:].strip()
    if remaining and not remaining.startswith("Your json report has been generated at:"):
        raise ValueError("Unexpected trailing text in a per-mutant result block")
    return rows


def parse(evidence, trace_path):
    console = trace_path.read_text(encoding="utf-8-sig")
    report_path = evidence / "reports" / "mutation-report.json"
    report = json.loads(report_path.read_bytes())
    if not re.search(r"(?m)^Version: 5\.2\.0\s*$", console):
        raise ValueError("Expected the pinned Stryker.NET 5.2.0 console trace")
    if any(flag in console for flag in INCOMPLETE):
        raise ValueError("Trace reports a failed host attempt or timeout. Exact all-attempt counts cannot be certified.")
    discovery = re.findall(r"Number of tests found: (\d+) for project", console)
    if len(discovery) != 1:
        raise ValueError("Expected exactly one test project discovery count")
    expected_cases = int(discovery[0])
    active = Counter()
    for match in ACTIVE.finditer(console):
        if match[1] != match[2]:
            raise ValueError("Active mutation does not match its assigned ID")
        active[match[1]] += 1
    attempts_by_id = {}
    for event in LOG_EVENT.split(console):
        header = MESSAGES.match(event)
        if not header:
            continue
        identity = header[1]
        if identity in attempts_by_id:
            raise ValueError(f"Repeated terminal event block for mutant {identity}")
        attempts_by_id[identity] = terminal_results(event[header.end():])
    rows = []
    inventory = None
    for file_path, file in report["files"].items():
        path = PurePosixPath(file_path.replace("\\", "/"))
        if path.parent.name != "Authentication" or path.name not in AUTH_FILES:
            continue
        for mutant in file["mutants"]:
            identity = mutant["id"]
            status = mutant["status"]
            tests = attempts_by_id.pop(identity, {})
            states = Counter(tests.values())
            if status in ("Killed", "Survived"):
                if active.pop(identity, 0) != 1 or len(tests) != expected_cases or (
                        states.keys() - {"passed", "failed", "error", "skipped"}):
                    raise ValueError(f"Mutant {identity} did not report one complete full-suite session")
                if (status == "Killed") != (states["failed"] + states["error"] > 0):
                    raise ValueError(f"Mutant {identity} verdict contradicts the test results")
                if inventory is None:
                    inventory = set(tests)
                if inventory != set(tests):
                    raise ValueError(f"Mutant {identity} used a different xUnit test inventory")
            elif status not in ("Ignored", "CompileError") or tests:
                raise ValueError(f"Unexpected non-executed mutant {identity} status {status}")
            rows.append({
                "id": int(identity),
                "file": path.name,
                "line": mutant["location"]["start"]["line"],
                "status": status,
                "statusReason": mutant.get("statusReason"),
                "casesReported": len(tests),
                "testsExecuted": len(tests) - states["skipped"],
                "passed": states["passed"],
                "failed": states["failed"],
                "errors": states["error"],
                "skipped": states["skipped"],
            })
    if not inventory or attempts_by_id or active:
        raise ValueError("Report IDs do not account for every recorded activation and result block")
    statuses = Counter(row["status"] for row in rows)
    runnable = statuses["Killed"] + statuses["Survived"]
    return {
        "schemaVersion": 1,
        "strykerVersion": "5.2.0",
        "runner": "Microsoft Testing Platform, xUnit v3",
        "discoveredCases": expected_cases,
        "runnableMutants": runnable,
        "statuses": dict(statuses),
        "rawMutationScorePercent": round(100 * statuses["Killed"] / runnable, 4),
        "mutantCaseTotals": {key: sum(row[key] for row in rows)
                             for key in ("casesReported", "testsExecuted", "passed", "failed", "errors", "skipped")},
        "mutants": sorted(rows, key=lambda row: row["id"]),
        "testInventory": sorted(inventory),
        "evidence": {path.as_posix(): hashlib.sha256(path.read_bytes()).hexdigest()
                     for path in (trace_path, report_path)},
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--trace", type=Path)
    args = parser.parse_args()
    result = parse(args.evidence, args.trace or args.evidence / "console.log")
    args.output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(f"{result['runnableMutants']} complete sessions, "
          f"{result['mutantCaseTotals']['casesReported']} terminal xUnit results.")


if __name__ == "__main__":
    main()
