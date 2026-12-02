"""Verify Stryker candidates by recompiling each in a disposable workspace."""

import argparse
import concurrent.futures
import hashlib
import io
import json
import shutil
import subprocess
import tarfile
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
FILES = {"ApiKeyAuthentication.cs", "ApiKeyAuthenticationHandler.cs"}
BUILD = ["dotnet", "build", "Products.slnx", "-c", "Release", "--no-restore"]
TEST = ["dotnet", "test", "Products.slnx", "-c", "Release", "--no-build"]


def execute(command, root, log):
    try:
        with log.open("w", encoding="utf-8") as stream:
            return subprocess.run(command, cwd=root, stdout=stream, stderr=subprocess.STDOUT,
                                  timeout=180, check=False).returncode
    except subprocess.TimeoutExpired:
        return None


def test(root, evidence, name, test_filter=None):
    command = [*TEST, "--logger", f"trx;LogFileName={name}.trx",
               "--results-directory", str(evidence)]
    if test_filter:
        command.extend(("--filter", test_filter))
    exit_code = execute(command, root, evidence / f"{name}.log")
    if exit_code is None:
        return "Timeout", []
    trx = evidence / f"{name}.trx"
    if not trx.exists():
        return "Unresolved", []
    results = ET.parse(trx).findall(".//{*}UnitTestResult")
    failures = [item for item in results if item.get("outcome") == "Failed"]
    details = ["".join(item.itertext()) for item in failures]
    names = [item.get("testName").split("(")[0] for item in failures]
    if exit_code == 1 and failures and not any("DockerUnavailableException" in item for item in details):
        return "Killed", names
    if exit_code != 0 or not results or any(item.get("outcome") != "Passed" for item in results):
        return "Unresolved", names
    return "Passed", []


def offset(text, location):
    lines = text.splitlines(keepends=True)
    return sum(map(len, lines[:location["line"] - 1])) + location["column"] - 1


def focused_filter(file, start):
    if file == "ApiKeyAuthentication.cs" and start > 29:
        return "FullyQualifiedName~OpenApi_documents_API_key_requirement_for_both_product_operations"
    return "|".join(("DisplayName~AUTH-01/get-product/valid", "DisplayName~AUTH-01/get-product/missing",
                     "FullyQualifiedName~Given_allowlisted_digests_for_invalid_credential_shapes",
                     "FullyQualifiedName~Given_repeated_configured_digest"))


def run_candidate(root, evidence, file, mutant, original):
    identity = mutant["id"]
    results = evidence / identity
    results.mkdir()
    target = root / "Products.Api" / "Authentication" / file
    actual = target.read_text(encoding="utf-8-sig")
    if actual != original:
        raise ValueError(f"The mutation template differs from {file}")
    start = offset(actual, mutant["location"]["start"])
    end = offset(actual, mutant["location"]["end"])
    changed = actual[:start] + mutant["replacement"] + actual[end:]
    if changed == actual:
        raise ValueError(f"Mutation {identity} makes no source change")
    target.write_text(changed, encoding="utf-8")
    try:
        build = execute(BUILD, root, results / "build.log")
        names = []
        if build is None:
            status = "Timeout"
        elif build != 0:
            compiler_error = " error CS" in (results / "build.log").read_text(encoding="utf-8")
            status = "CompileError" if compiler_error else "Unresolved"
        else:
            status, names = test(root, results, "focused", focused_filter(file, mutant["location"]["start"]["line"]))
            if status in ("Passed", "Unresolved"):
                status, names = test(root, results, "full")
            if status == "Passed":
                status = "Survived"
        row = {"id": identity, "file": file, "line": mutant["location"]["start"]["line"],
               "kind": mutant["mutatorName"], "result": status, "failedTests": names}
        (results / "result.json").write_text(json.dumps(row, indent=2) + "\n", encoding="utf-8")
        print(f"{identity}: {status}", flush=True)
        return row
    finally:
        target.write_text(actual, encoding="utf-8")


def run_batch(batch, snapshot, evidence):
    with tempfile.TemporaryDirectory(prefix="auth-mutation-worker-") as temp:
        root = Path(temp) / "workspace"
        shutil.copytree(snapshot, root)
        if execute(["dotnet", "restore", "Products.slnx"], root,
                   evidence / f"restore-{batch[0][1]['id']}.log") != 0:
            raise RuntimeError("Mutation worker could not restore")
        return [run_candidate(root, evidence, *candidate) for candidate in batch]


def take_snapshot(target, revision):
    if revision:
        archive = subprocess.check_output(["git", "archive", revision], cwd=ROOT)
        with tarfile.open(fileobj=io.BytesIO(archive)) as source:
            source.extractall(target, filter="data")
    else:
        shutil.copytree(ROOT, target, ignore=shutil.ignore_patterns(
            ".git", ".vs", "bin", "obj", "TestResults", "stack-reports"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    parser.add_argument("evidence", type=Path)
    parser.add_argument("--revision", help="Git baseline instead of the working copy")
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument("--candidate", action="append", help="Recheck only these Stryker IDs")
    args = parser.parse_args()
    if args.workers < 1:
        parser.error("--workers must be at least one")
    report_bytes = args.report.read_bytes()
    report = json.loads(report_bytes)
    candidates = sorted([
        (Path(path).name, mutant, entry["source"].replace("\r\n", "\n"))
        for path, entry in report["files"].items()
        if Path(path).name in FILES and Path(path).parent.name == "Authentication"
        for mutant in entry["mutants"]
        if (mutant["id"] in args.candidate if args.candidate else mutant["status"] != "Ignored")
    ], key=lambda candidate: int(candidate[1]["id"]))
    if not candidates or (args.candidate and {item[1]["id"] for item in candidates} != set(args.candidate)):
        parser.error("The report did not contain all requested candidates")
    evidence = args.evidence.resolve()
    evidence.mkdir(exist_ok=False, parents=True)
    output = {"revision": args.revision or "working copy", "testCommand": TEST, "buildCommand": BUILD,
              "templateSha256": hashlib.sha256(report_bytes).hexdigest(), "results": []}
    batches = [candidates[i::args.workers] for i in range(min(args.workers, len(candidates)))]
    with tempfile.TemporaryDirectory(prefix="auth-mutation-snapshot-") as temp:
        snapshot = Path(temp) / "workspace"
        take_snapshot(snapshot, args.revision)
        output["inputSha256"] = {
            str(path.relative_to(snapshot)): hashlib.sha256(path.read_bytes()).hexdigest()
            for pattern in ("Products.Api/Authentication/*.cs", "Products.Api/Program.cs",
                            "Products.Api.Tests/*.cs", "Products.Api.Tests/*.csproj",
                            "Products.Api.Tests/Fixtures/*.json",
                            "engineering/features/AUTH-01-api-key-authentication/test-design/deterministic-cases.json",
                            "engineering/features/AUTH-01-api-key-authentication/test-design/properties.json")
            for path in snapshot.glob(pattern)
        }
        with concurrent.futures.ThreadPoolExecutor(max_workers=args.workers) as executor:
            jobs = [executor.submit(run_batch, batch, snapshot, evidence) for batch in batches]
            for job in concurrent.futures.as_completed(jobs):
                output["results"].extend(job.result())
                output["results"].sort(key=lambda row: int(row["id"]))
                (evidence / "outcomes.json").write_text(json.dumps(output, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
