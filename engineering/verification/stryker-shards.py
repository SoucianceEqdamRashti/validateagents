"""Partition the checked-in Stryker scope and gate the combined native results."""

import argparse
from collections import Counter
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
        "**/Shared/Authentication/ApiKeyAuthentication*.cs",
    ),
}
SCOREABLE = ("Killed", "Timeout", "Survived", "NoCoverage")
UNSCORED = ("Ignored", "CompileError")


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
    for file in report["testFiles"].values():
        if not isinstance(file.get("tests"), list):
            raise ValueError(f"{path} lacks a native test list")
        for test in file["tests"]:
            name = test["name"]
            if not isinstance(name, str) or not name:
                raise ValueError(f"{path} has an invalid native test name")
            tests[name] += 1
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
            if status in UNSCORED:
                continue
            if status not in SCOREABLE:
                raise ValueError(f"{path} contains an incomplete or unknown status {status}")
            if owner is None or (expected_shard is not None and owner != expected_shard):
                raise ValueError(f"{path} includes a scoreable mutant outside its scope in {relative}")
            identity = mutant_identity(relative, mutant)
            if identity in results:
                raise ValueError(f"{path} repeats a scoreable mutant in {relative}")
            results[identity] = status
    return results, tests


def merge(config, artifact_root, summary, baseline=None):
    results = {}
    campaign_tests = None
    rows = [
        "| Scope | Killed | Timeout | Survived | No coverage | Total |",
        "| --- | ---: | ---: | ---: | ---: | ---: |",
    ]

    def row(label, mutants):
        counts = Counter(mutants.values())
        entries = [label, *(str(counts[key]) for key in SCOREABLE), str(len(mutants))]
        return "| " + " | ".join(entries) + " |"

    for shard in SHARDS:
        path = artifact_root / f"prod07-mutation-{shard}" / "mutation-report.json"
        shard_results, shard_tests = read_report(path, shard)
        if campaign_tests is None:
            campaign_tests = shard_tests
        elif shard_tests != campaign_tests:
            raise ValueError(f"Shard {shard} discovered a different test population")
        if results.keys() & shard_results.keys():
            raise ValueError(f"Shard {shard} repeats a scoreable mutant from another shard")
        results.update(shard_results)
        rows.append(row(shard, shard_results))
    if not results:
        raise ValueError("No shard produced scoreable mutation evidence")
    rows.append(row("Combined", results))

    threshold = config["stryker-config"]["thresholds"]["break"]
    detected = sum(status in ("Killed", "Timeout") for status in results.values())
    passed = detected * 100 >= threshold * len(results)
    notes = ["", f"Each shard discovered the same {sum(campaign_tests.values())} tests.",
             f"Combined score {detected * 100 / len(results):.2f}% "
             f"({detected}/{len(results)}), required {threshold}%."]
    current_timeouts = {key for key, status in results.items() if status == "Timeout"}

    def describe_timeouts(title, identities):
        if identities:
            notes.extend(["", title, ""])
            notes.extend(f"- `{path}:{line}:{column}` ({mutator})"
                         for path, line, column, _, _, mutator, _ in sorted(identities))

    if baseline is not None:
        original, original_tests = read_report(baseline)
        if original_tests != campaign_tests:
            raise ValueError("The unsharded report discovered a different test population")
        rows.append(row("Unsharded", original))
        missing = original.keys() - results.keys()
        added = results.keys() - original.keys()
        transitions = Counter(
            (original[key], results[key]) for key in original.keys() & results.keys()
            if original[key] != results[key]
        )
        notes.append(f"Mutant identity comparison: {len(missing)} missing, {len(added)} added.")
        if transitions:
            notes.append("Changed outcomes: " + ", ".join(
                f"{before} → {after} ({count})" for (before, after), count in sorted(transitions.items())
            ) + ".")
        original_timeouts = {key for key, status in original.items() if status == "Timeout"}
        describe_timeouts("New timeouts", current_timeouts - original_timeouts)
        describe_timeouts("Previous timeouts no longer reported", original_timeouts - current_timeouts)
        passed = passed and not missing and not added
    else:
        describe_timeouts("Timed-out variants", current_timeouts)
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
    args = parser.parse_args()
    try:
        config = load_config(args.master)
        if args.command == "plan":
            print(json.dumps({"include": [{"shard": shard} for shard in SHARDS]}, separators=(",", ":")))
        elif args.command == "config":
            write_config(config, args.shard, args.output)
        elif args.command == "merge":
            return merge(config, args.artifacts, args.summary, args.baseline)
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        parser.exit(1, f"Mutation evidence error: {error}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
