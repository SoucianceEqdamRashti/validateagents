"""Partition the checked-in Stryker scope and gate the combined native results."""

import argparse
from collections import Counter
from dataclasses import dataclass
from html import escape
import json
from pathlib import Path, PurePosixPath
import sys


SHARDS = {
    "bulk": (
        "**/Products/BulkUpdate/*.cs",
        "**/Products/Shared/ProductPreconditions.cs",
    ),
    "approval": (
        "**/Products/Approval/*.cs",
        "**/Products/Shared/Approval/*.cs",
        "**/Shared/Configuration/ProductApprovalConfiguration.cs",
    ),
    "persistence": (
        "**/Products/Publish/ProductUpdateOutbox.cs",
        "**/Shared/Persistence/ProductsDbContext.cs",
        "**/Products/Update/UpdateProductEndpoint.cs",
    ),
    "endpoints": (
        "**/Products/Add/AddProductEndpoint.cs",
        "**/Products/Delete/DeleteProductEndpoint.cs",
        "**/Products/Get/GetProductEndpoint.cs",
        "**/Products/Shared/ProductEndpoints.cs",
        "**/Products/Shared/UpdateProductRequest.cs",
    ),
    "authentication": (
        "**/Shared/Authentication/ApiKeyAuthentication*.cs",
    ),
}
SCOREABLE = ("Killed", "Timeout", "Survived", "NoCoverage")
UNSCORED = ("Ignored", "CompileError")


@dataclass(frozen=True)
class Evidence:
    status: str
    reason: str
    covered_by: tuple
    killed_by: tuple
    source: str


def load_json(path):
    with path.open(encoding="utf-8-sig") as file:
        return json.load(file)


def load_config(path):
    config = load_json(path)
    options = config["stryker-config"]
    assigned = [pattern for group in SHARDS.values() for pattern in group]
    if Counter(options["mutate"]) != Counter(assigned) or len(assigned) != len(set(assigned)):
        raise ValueError("Shard assignments must partition all configured mutate patterns exactly once")
    threshold = options["thresholds"]["break"]
    if type(threshold) is not int or not 1 <= threshold <= 100:
        raise ValueError("The main configuration must specify a positive integer break threshold")
    if "json" not in options["reporters"]:
        raise ValueError("The main configuration must retain native JSON reports")
    return config


def write_config(config, shard, output):
    options = config["stryker-config"]
    shard_options = options | {
        "mutate": list(SHARDS[shard]),
        "thresholds": options["thresholds"] | {"break": 0},
    }
    output.write_text(json.dumps(config | {"stryker-config": shard_options}, indent=2) + "\n",
                      encoding="utf-8")


def normalize_path(value):
    return PurePosixPath(value.replace("\\", "/"))


def file_owner(relative):
    owners = [
        shard for shard, patterns in SHARDS.items()
        if any(relative.match(pattern.removeprefix("**/")) for pattern in patterns)
    ]
    if len(owners) > 1:
        raise ValueError(f"{relative} belongs to more than one shard")
    return owners[0] if owners else None


def mutant_identity(relative, mutant):
    location = mutant["location"]
    start = location["start"]
    end = location["end"]
    position = (start["line"], start["column"], end["line"], end["column"])
    mutator, replacement = mutant["mutatorName"], mutant["replacement"]
    if any(type(point) is not int or point < 1 for point in position):
        raise ValueError(f"{relative} has an invalid mutation location")
    if not isinstance(mutator, str) or not mutator or not isinstance(replacement, str):
        raise ValueError(f"{relative} has an invalid mutation description")
    return (relative.as_posix(), *position, mutator, replacement)


def read_report(path, expected_shard=None):
    report = load_json(path)
    if (report.get("schemaVersion") != "2" or not isinstance(report.get("files"), dict)
            or not report["files"] or not isinstance(report.get("testFiles"), dict)
            or not report["testFiles"]):
        raise ValueError(f"{path} lacks the native Stryker v2 report data")
    root = normalize_path(report["projectRoot"])
    if not root.parts:
        raise ValueError(f"{path} lacks the native project root")
    tests = Counter()
    names = {}
    for file in report["testFiles"].values():
        if not isinstance(file.get("tests"), list):
            raise ValueError(f"{path} lacks a native test list")
        for test in file["tests"]:
            name = test["name"]
            if not isinstance(name, str) or not name:
                raise ValueError(f"{path} has an invalid native test name")
            test_id = test["id"]
            if not isinstance(test_id, str) or not test_id or test_id in names:
                raise ValueError(f"{path} has an invalid or repeated native test ID")
            tests[name] += 1
            names[test_id] = name
    if not tests:
        raise ValueError(f"{path} contains no discovered tests")
    results = {}
    seen_files = set()
    for raw_path, file in report["files"].items():
        file_path = normalize_path(raw_path)
        relative = file_path.relative_to(root) if file_path.is_relative_to(root) else file_path
        if (not relative.parts or relative.is_absolute() or ":" in relative.parts[0]
                or ".." in relative.parts or relative in seen_files):
            raise ValueError(f"{path} has an invalid or repeated file path {raw_path}")
        seen_files.add(relative)
        owner = file_owner(relative)
        if not isinstance(file.get("mutants"), list):
            raise ValueError(f"{path} has no mutant list for {relative}")
        for mutant in file["mutants"]:
            status = mutant["status"]
            if status in UNSCORED and (owner is None or expected_shard not in (None, owner)):
                continue
            if status not in SCOREABLE + UNSCORED:
                raise ValueError(f"{path} contains an incomplete or unknown status {status}")
            if owner is None or (expected_shard is not None and owner != expected_shard):
                raise ValueError(f"{path} includes a scoreable mutant outside its scope in {relative}")
            identity = mutant_identity(relative, mutant)
            if identity in results:
                raise ValueError(f"{path} repeats a native mutant in {relative}")
            results[identity] = Evidence(
                status, mutant.get("statusReason", ""),
                tuple(names[key] for key in mutant.get("coveredBy", [])),
                tuple(names[key] for key in mutant.get("killedBy", [])),
                file.get("source", ""),
            )
    return results, tests


def critical_outcomes(rules, evidence):
    results = []
    seen = set()
    for rule in rules:
        requirement, path, source, operator, replacement, designated = (
            rule[key] for key in ("requirement", "file", "source", "operator", "replacement", "test")
        )
        if not all(isinstance(value, str) and value for value in (requirement, path, source, operator, designated)):
            raise ValueError("Critical mutation rules must name the requirement, source, operator and detecting test")
        selector = (path, source, operator, replacement, rule.get("context", ""))
        if selector in seen or file_owner(PurePosixPath(path)) is None:
            raise ValueError(f"Duplicate or out-of-scope critical mutation rule for {requirement}")
        seen.add(selector)
        matches = []
        for identity, item in evidence.items():
            if (identity[0], *identity[-2:]) != (path, operator, replacement):
                continue
            line, column, end_line, end_column = (point - 1 for point in identity[1:5])
            lines = item.source.splitlines()
            if end_line >= len(lines):
                continue
            span = lines[line: end_line + 1]
            span[-1] = span[-1][:end_column]
            span[0] = span[0][column:]
            context = "\n".join(lines[max(0, line - 5):end_line + 1])
            if source == "\n".join(span) and rule.get("context", "") in context:
                matches.append((identity, item))
        if len(matches) != 1:
            results.append((rule, None, f"Expected one native variant, found {len(matches)}", False))
            continue
        identity, item = matches[0]
        if item.status == "Ignored" and item.reason == "Removed by since filter" and designated in item.covered_by:
            results.append((rule, identity, "Outside this affected run with designated coverage", True))
            continue
        killed_by_designated = designated in item.killed_by
        passed = item.status == "Killed" and killed_by_designated
        result = item.status if item.status != "Killed" or killed_by_designated else "Killed without the designated test"
        results.append((rule, identity, result, passed))
    return results


def report_outcomes(notes, mutations, critical):
    marked = {identity for _, identity, _, _ in critical if identity is not None}
    if critical:
        notes.extend(["", "### Critical mutations", "",
                      "| Requirement | File | Result | Designated test |",
                      "| --- | --- | --- | --- |"])
        for rule, identity, result, _ in critical:
            location = f"{rule['file']}:{identity[1]}" if identity else rule["file"]
            notes.append(f"| {escape(rule['requirement'])} | `{escape(location)}` | {result} | `{escape(rule['test'])}` |")
    notes.extend(["", "### Mutations needing review", ""])
    exceptions = [(key, item) for key, item in sorted(mutations.items()) if item.status != "Killed"]
    for key, item in exceptions[:40]:
        path, line, column, _, _, operator, replacement = key
        risk = "Critical" if key in marked else "Aggregate only"
        notes.append(f"- **{risk} · {item.status}** at `{escape(path)}:{line}:{column}` ({escape(operator)})")
        notes.append(f"  - Replacement <code>{escape(' '.join(replacement.split()))}</code>")
        tests = sorted(set(item.covered_by))
        if tests:
            notes.append("  - Covering test candidates")
            notes.extend(f"    - <code>{escape(test)}</code>" for test in tests[:3])
            if len(tests) > 3:
                notes.append(f"    - {len(tests) - 3} more in the mutation diagnostics artifact")
        else:
            notes.append("  - No covering test names recorded")
    if not exceptions:
        notes.append("No scoreable mutation needs review.")
    if len(exceptions) > 40:
        notes.append(f"\nSee the mutation diagnostics artifact for all {len(exceptions)} review outcomes.")


def write_diagnostics(path, mutations, critical):
    obligations = {identity: rule["requirement"] for rule, identity, _, _ in critical}
    variants = []
    for key, item in sorted(mutations.items()):
        file, line, column, end_line, end_column, operator, replacement = key
        variants.append({
            "file": file, "line": line, "column": column, "endLine": end_line, "endColumn": end_column,
            "operator": operator, "replacement": replacement, "status": item.status, "selectionReason": item.reason,
            "criticalRequirement": obligations.get(key),
            "coveredBy": sorted(set(item.covered_by)), "killedBy": sorted(set(item.killed_by)),
        })
    path.write_text(json.dumps({
        "critical": [{"rule": rule, "outcome": outcome, "passed": passed} for rule, _, outcome, passed in critical],
        "mutations": variants,
    }, indent=2) + "\n", encoding="utf-8")


def merge(config, artifact_root, summary, baseline=None, rules=(), diagnostics=None):
    results = {}
    evidence = {}
    campaign_tests = None
    rows = [
        "| Scope | Killed | Timeout | Survived | No coverage | Total |",
        "| --- | ---: | ---: | ---: | ---: | ---: |",
    ]

    def row(label, mutants):
        counts = Counter(item.status for item in mutants.values())
        entries = [label, *(str(counts[key]) for key in SCOREABLE), str(len(mutants))]
        return "| " + " | ".join(entries) + " |"

    for shard in SHARDS:
        path = artifact_root / f"prod07-mutation-{shard}" / "mutation-report.json"
        shard_evidence, shard_tests = read_report(path, shard)
        shard_results = {key: item for key, item in shard_evidence.items() if item.status in SCOREABLE}
        if campaign_tests is None:
            campaign_tests = shard_tests
        elif shard_tests != campaign_tests:
            raise ValueError(f"Shard {shard} discovered a different test population")
        if results.keys() & shard_results.keys():
            raise ValueError(f"Shard {shard} repeats a scoreable mutant from another shard")
        results.update(shard_results)
        evidence.update(shard_evidence)
        rows.append(row(shard, shard_results))
    if not results:
        raise ValueError("No shard produced scoreable mutation evidence")
    rows.append(row("Combined", results))

    threshold = config["stryker-config"]["thresholds"]["break"]
    killed = sum(item.status == "Killed" for item in results.values())
    detected = sum(item.status in ("Killed", "Timeout") for item in results.values())
    passed = detected * 100 >= threshold * len(results)
    notes = ["", f"Each shard discovered the same {sum(campaign_tests.values())} tests.",
             f"Combined score {detected * 100 / len(results):.2f}% "
             f"({detected}/{len(results)}), required {threshold}%.",
             f"Score excluding timeout credit {killed * 100 / len(results):.2f}% ({killed}/{len(results)})."]
    current_timeouts = {key for key, item in results.items() if item.status == "Timeout"}

    def describe_timeouts(title, identities):
        if identities:
            notes.extend(["", title, ""])
            notes.extend(f"- `{path}:{line}:{column}` ({mutator})"
                         for path, line, column, _, _, mutator, _ in sorted(identities))

    if baseline is not None:
        original, original_tests = read_report(baseline)
        original = {key: item for key, item in original.items() if item.status in SCOREABLE}
        if original_tests != campaign_tests:
            raise ValueError("The unsharded report discovered a different test population")
        rows.append(row("Unsharded", original))
        missing = original.keys() - results.keys()
        added = results.keys() - original.keys()
        transitions = Counter(
            (original[key].status, results[key].status) for key in original.keys() & results.keys()
            if original[key].status != results[key].status
        )
        notes.append(f"Mutant identity comparison: {len(missing)} missing, {len(added)} added.")
        if transitions:
            notes.append("Changed outcomes: " + ", ".join(
                f"{before} → {after} ({count})" for (before, after), count in sorted(transitions.items())
            ) + ".")
        original_timeouts = {key for key, item in original.items() if item.status == "Timeout"}
        describe_timeouts("New timeouts", current_timeouts - original_timeouts)
        describe_timeouts("Previous timeouts no longer reported", original_timeouts - current_timeouts)
        passed = passed and not missing and not added
    critical = critical_outcomes(rules, evidence)
    passed = passed and all(outcome_passed for _, _, _, outcome_passed in critical)
    report_outcomes(notes, results, critical)
    if diagnostics is not None:
        write_diagnostics(diagnostics, results, critical)
    verdict = "Mutation gate passed." if passed else "Mutation gate failed."
    with summary.open("a", encoding="utf-8") as file:
        file.write("\n".join([*rows, *notes, "", verdict]) + "\n")
    print(verdict)
    return 0 if passed else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for command in ("plan", "config", "merge"):
        commands.add_parser(command).add_argument("master", type=Path)
    commands.choices["config"].add_argument("shard", choices=SHARDS)
    commands.choices["config"].add_argument("output", type=Path)
    commands.choices["merge"].add_argument("artifacts", type=Path)
    commands.choices["merge"].add_argument("summary", type=Path)
    commands.choices["merge"].add_argument("--baseline", type=Path)
    commands.choices["merge"].add_argument("--critical", type=Path, action="append", default=[])
    commands.choices["merge"].add_argument("--diagnostics", type=Path)
    args = parser.parse_args()
    try:
        config = load_config(args.master)
        if args.command == "plan":
            print(json.dumps({"include": [{"shard": shard} for shard in SHARDS]}, separators=(",", ":")))
        elif args.command == "config":
            write_config(config, args.shard, args.output)
        elif args.command == "merge":
            rules = []
            for path in args.critical:
                declared = load_json(path)
                if not isinstance(declared, list) or not declared:
                    raise ValueError(f"{path} must contain at least one critical mutation rule")
                rules.extend(declared)
            return merge(config, args.artifacts, args.summary, args.baseline, rules, args.diagnostics)
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        parser.exit(1, f"Mutation evidence error: {error}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
