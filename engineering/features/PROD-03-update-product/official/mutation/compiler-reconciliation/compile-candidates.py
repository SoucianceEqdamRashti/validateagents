"""Reconfirm the eleven archived C# compiler rejections against the frozen campaign."""

import hashlib
import json
import re
import shutil
import subprocess
import sys
import tempfile
from importlib import import_module
from pathlib import Path
from time import perf_counter

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
native = import_module("run-native")
literal = native.literal
ROOT = native.ROOT
OUT = HERE / "execution"
IDS = ("83", "84", "94", "100", "101", "104", "109", "131", "167", "172", "177")
TEST = "ProductUpdateTests.Given_development_openapi_When_read_Then_put_declares_api_key_and_condition"
BUILD = ["dotnet", "build", native.TEST_PROJECT, "--configuration", "Release", "--nologo",
         "--disable-build-servers", "--source", str(native.CACHE)]


def stage(command, workspace, log):
    log.parent.mkdir(parents=True, exist_ok=True)
    started = perf_counter()
    with log.open("xb") as stream:
        result = subprocess.run(command, cwd=workspace, env=native.environment(workspace),
                                stdin=subprocess.DEVNULL, stdout=stream, stderr=subprocess.STDOUT, timeout=120)
    return {
        "command": json.dumps(command, separators=(",", ":")),
        "exitCode": result.returncode, "logPath": native.project_path(log), "timedOut": False,
    }, round(perf_counter() - started, 3)


def main():
    started = perf_counter()
    OUT.mkdir()
    plan_path = native.OUTPUT / "plan.json"
    snapshot_path = native.OUTPUT / "campaign-snapshot.json"
    plan = literal.read_json(plan_path)
    snapshot = literal.read_json(snapshot_path)["inputs"]
    literal.verify_inputs(ROOT, plan["inputs"])
    literal.verify_inputs(ROOT, snapshot)
    env = literal.read_json(native.OUTPUT / "execution-environment.json")
    pins = env["versions"]
    sdk = native.probe(["dotnet", "--version"])
    csc = Path(shutil.which("dotnet")).resolve().parent / "sdk" / sdk / "Roslyn/bincore/csc.dll"
    compiler = native.probe(["dotnet", str(csc), "-version"])
    runtimes = native.probe(["dotnet", "--list-runtimes"])
    if (sdk != pins["sdk"] or compiler != pins["compiler"] or literal.digest(csc) != env["compilerSha256"]
            or not any(line.split()[:2] == ["Microsoft.NETCore.App", pins["runtime"]]
                       for line in runtimes.splitlines())):
        raise ValueError("The installed SDK, Roslyn or runtime differs from the native campaign")
    tools = {role: pins[role] for role in ("compiler", "runtime", "runner")}
    literal.write_json(OUT / "tool-provenance.json", {
        "sdk": sdk, "compilerPath": str(csc), "compilerSha256": literal.digest(csc),
        "compilerVersion": compiler, "installedRuntimes": runtimes.splitlines(),
        "packageSource": str(native.CACHE), "runnerEvidence": "pristine-test.log",
    })
    history = literal.read_json(native.OUTPUT / "historical-candidates.json")
    ledger = literal.read_json(native.OUTPUT / "targeted-measurement.json")
    rows = {row["id"]: row for row in ledger["mutants"]}
    report = literal.read_json(native.OUTPUT / "primary/report.json")
    uid, = [test["id"] for source in report["testFiles"].values()
            for test in source["tests"] if test["name"] == TEST]
    test_command = ["dotnet", "run", "--project", native.TEST_PROJECT, "--configuration", "Release",
                    "--no-build", "--no-restore", "--", "--filter-uid", uid,
                    "--pre-enumerate-theories", "on", "--report-xunit-trx",
                    "--report-xunit-trx-filename", "literal.trx", "--results-directory",
                    ".literal-mutation-results"]
    inputs = {path: sha for path, sha in plan["inputs"].items() if path != plan["greenEvidence"]}
    inputs.update(native.exact_inputs([
        native.project_path(Path(__file__)), native.project_path(plan_path),
        native.project_path(OUT / "tool-provenance.json"),
        native.project_path(native.OUTPUT / "targeted-measurement.json"),
    ]))
    with tempfile.TemporaryDirectory(prefix="prod03-compiler-reconciliation-") as directory:
        scratch = Path(directory)
        pristine = scratch / "pristine"
        literal.copy_snapshot(ROOT, pristine, snapshot)
        control, control_seconds = stage(BUILD, pristine, OUT / "pristine-build.log")
        if control["exitCode"] != 0:
            raise RuntimeError("The pristine test project failed to build")
        baseline, baseline_seconds = stage(test_command, pristine, OUT / "pristine-test.log")
        if baseline["exitCode"] != 0:
            raise RuntimeError("The pristine test failed")
        trx = OUT / "pristine-test.trx"
        shutil.copyfile(pristine / ".literal-mutation-results/literal.trx", trx)
        baseline["trxPath"] = native.project_path(trx)
        literal.verify_inputs(pristine, snapshot)
        inputs.update(native.exact_inputs([control["logPath"], baseline["logPath"], baseline["trxPath"]]))
        for candidate_id in IDS:
            row = rows[candidate_id]
            candidate = row["candidate"]
            if candidate != history[candidate_id] or row["status"] != "unresolved":
                raise ValueError(f"Historical candidate differs from the frozen ledger: {candidate_id}")
            stage_root = scratch / candidate_id
            literal.copy_snapshot(ROOT, stage_root, snapshot)
            source = stage_root / candidate["file"]
            transformed = literal.mutate(source.read_bytes(), candidate)
            source.write_bytes(transformed)
            transformed_sha = hashlib.sha256(transformed).hexdigest()
            expected_inputs = snapshot | {candidate["file"]: transformed_sha}
            literal.verify_inputs(stage_root, expected_inputs)
            destination = OUT / candidate_id
            compilation, duration = stage(BUILD, stage_root, destination / "compilation.log")
            literal.verify_inputs(stage_root, expected_inputs)
            archived = destination / source.name
            archived.write_bytes(transformed)
            archived_path = native.project_path(archived)
            if literal.digest(archived) != transformed_sha:
                raise RuntimeError("Transformed source archive differs from the compiled source")
            record_inputs = inputs | native.exact_inputs([compilation["logPath"], archived_path])
            literal.write_json(destination / "execution.json", {
                "schemaVersion": 2, "platform": "mtp", "producer": "PROD-03 compiler reconciliation operator",
                "inputs": record_inputs, "candidate": candidate, "mutatedSourceSha256": transformed_sha,
                "mutatedSourcePath": archived_path, "tests": [TEST], "toolVersions": tools,
                "pristineCompilation": control, "compilation": compilation,
                "testCases": [{"id": uid, "test": TEST, "testProject": native.TEST_PROJECT, "baseline": baseline}],
            })
            log = ROOT / compilation["logPath"]
            diagnostics = sorted(set(re.findall(
                r"^.*\berror [A-Z]+[0-9]+:.*$", log.read_text(encoding="utf-8"), flags=re.M)))
            literal.write_json(destination / "observation.json", {
                "id": candidate_id, "candidateIdentity": row["candidateIdentity"], "nativeStatus": row["nativeStatus"],
                "durationSeconds": duration, "exitCode": compilation["exitCode"], "diagnostics": diagnostics,
            })
    literal.verify_inputs(ROOT, inputs)
    literal.write_json(OUT / "timing.json", {
        "totalSeconds": round(perf_counter() - started, 3),
        "pristineBuildSeconds": control_seconds, "pristineTestSeconds": baseline_seconds,
        "literalCompilations": len(IDS), "mutantRuntimeExecutions": 0,
    })


if __name__ == "__main__":
    main()
