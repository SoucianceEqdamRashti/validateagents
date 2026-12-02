"""Run isolated Quint/TLC mutations when the installed policy adapter cannot accept policy v1."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def run(command, cwd, environment):
    return subprocess.run(
        [str(argument) for argument in command],
        cwd=cwd,
        env=environment,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        timeout=120,
        check=False,
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--plan", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--work", required=True, type=Path)
    parser.add_argument("--node", required=True, type=Path)
    parser.add_argument("--cli", required=True, type=Path)
    parser.add_argument("--java", required=True, type=Path)
    parser.add_argument("--exporter", required=True, type=Path)
    args = parser.parse_args()
    root = args.root.resolve()
    output = args.output.resolve()
    work = args.work.resolve()
    plan = read(args.plan)
    manifest_path = root / plan["verificationPlan"]
    manifest = read(manifest_path)
    specification = root / manifest["specification"]
    entry = root / manifest["verification"]["entrypoint"]
    source = specification.read_text(encoding="utf-8")
    properties = {item["id"]: item["symbol"] for item in manifest["properties"]}
    environment = dict(os.environ)
    environment["PATH"] = str(args.java.resolve().parent) + os.pathsep + environment["PATH"]

    for path, expected in manifest["inputs"].items():
        if digest(root / path) != expected:
            raise ValueError(f"Stale model input: {path}")
    if digest(entry) != manifest["generated"][0]["sha256"]:
        raise ValueError("Stale baseline extraction")

    output.mkdir(parents=True, exist_ok=False)
    work.mkdir(parents=True, exist_ok=False)
    runtime = output.parent / "tlc-runtime.json"
    baseline_log = output.parent / "safety.log"
    if b"No violation found" not in baseline_log.read_bytes():
        raise ValueError("A passing exhaustive baseline is required")

    def check(index_and_mutation):
        index, mutation = index_and_mutation
        name = mutation["id"]
        stage = work / name
        stage.mkdir()
        original = mutation["before"]
        if source.count(original) != 1:
            raise ValueError(f"Expected a unique literal edit in {name}")
        mutant_source = stage / specification.name
        mutant_source.write_text(
            source.replace(original, mutation["after"]), encoding="utf-8", newline="\n"
        )
        extraction = [
            "pwsh", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", args.exporter.resolve(),
            "-Specification", mutant_source, "-OutputRoot", stage / "generated",
        ]
        extraction_result = run(extraction, stage, environment)
        mutant_entry = stage / "generated" / entry.name
        if extraction_result.returncode or digest(entry) == digest(mutant_entry):
            raise ValueError(f"Mutant {name} did not produce an isolated changed extraction")
        symbols = [properties[property_id] for property_id in mutation["propertyIds"]]
        command = [
            args.node.resolve(), args.cli.resolve(), "verify", mutant_entry,
            "--backend=tlc", "--invariant=" + ",".join(symbols), "--apalache-version=0.62.4",
            f"--tlc-config={runtime}", "--verbosity=3", f"--server-endpoint=localhost:{18900 + index}",
        ]
        checked = run(command, stage, environment)
        log = output / f"{name}.log"
        log.write_bytes(checked.stdout)
        verdict = checked.stdout.decode("utf-8", errors="replace")
        violation = re.search(r"Invariant (\S+) is violated", verdict)
        detector = violation.group(1).rstrip(".") if violation else None
        if detector == "q_inv" and len(symbols) == 1:
            detector = symbols[0]
        if checked.returncode and detector in symbols and "State 1:" in verdict:
            status = "detected"
        elif not checked.returncode and "No violation found" in verdict:
            status = "survived"
        else:
            status = "unresolved"

        return {
            "id": name, "critical": mutation["critical"], "classification": status,
            "detector": detector, "exitCode": checked.returncode,
            "log": log.relative_to(root).as_posix(), "logSha256": digest(log),
            "mutantMarkdownSha256": digest(mutant_source), "mutantExtractionSha256": digest(mutant_entry),
            "verificationCommand": ["node", "quint", *[str(arg) for arg in command[2:]]],
        }

    with ThreadPoolExecutor(max_workers=2) as pool:
        results = list(pool.map(check, enumerate(plan["mutations"])))

    if digest(entry) != manifest["generated"][0]["sha256"]:
        raise ValueError("Baseline changed during mutation verification")
    evidence = {
        "status": "raw-tool-evidence",
        "inputs": {
            **manifest["inputs"],
            **{
                path.relative_to(root).as_posix(): digest(path)
                for path in (manifest_path, args.plan.resolve(), entry, runtime, baseline_log, Path(__file__).resolve())
            },
        },
        "results": results,
    }
    (output / "run.json").write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8", newline="\n")
    for result in results:
        print(result["id"], result["classification"], result["detector"])
    if any(result["classification"] != "detected" for result in results):
        raise SystemExit(1)


if __name__ == "__main__":
    main()
