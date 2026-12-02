"""Recheck one frozen, unmodified xUnit MTP case and observe its loaded module."""

import hashlib
import json
import os
import shutil
import subprocess
import tempfile
import time
from pathlib import Path
from xml.etree import ElementTree


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[4]
MUTATION = ROOT / "engineering/features/PROD-03-update-product/official/mutation"
PROJECT = "Products.Api.Tests/Products.Api.Tests.csproj"
METHOD = "ProductUpdateTests.Given_conditional_headers_When_put_runs_Then_only_an_exact_strong_match_is_accepted"
PROBE = ROOT.parent.parent / ("codex-local-config/skills/dotnet-test/skills/code-testing/"
                              "scripts/MutationModuleProbe/bin/Release/net10.0/MutationModuleProbe.dll")


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def stage(label, command, workspace, environment, seconds):
    log = HERE / f"{label}.log"
    started = time.monotonic()
    with log.open("xb") as stream:
        result = subprocess.run(command, cwd=workspace, env=environment, stdout=stream,
                                stderr=subprocess.STDOUT, timeout=seconds, check=False)
    return {"command": command, "exitCode": result.returncode, "log": log.name,
            "logSha256": sha(log), "seconds": round(time.monotonic() - started, 3)}


def main():
    snapshot = MUTATION / "campaign-snapshot.json"
    manifest = json.loads(snapshot.read_bytes())["inputs"]
    plan = json.loads((MUTATION / "plan.json").read_bytes())
    assert plan["inputs"][snapshot.relative_to(ROOT).as_posix()] == sha(snapshot)
    assert sha(PROBE) == "43c0f2fe4211c028fdc416de939e9f8c97d3e9f9182bb832562fd03b99c9dc3c"
    versions = subprocess.check_output(["dotnet", "--list-runtimes"], text=True).splitlines()
    assert any(line.startswith("Microsoft.NETCore.App 10.0.11 ") for line in versions)
    assert subprocess.check_output(["dotnet", "--version"], text=True).strip() == "10.0.111"
    with tempfile.TemporaryDirectory(prefix="prod03-136-pristine-") as directory:
        workspace = Path(directory)
        for path, digest in manifest.items():
            origin = ROOT / path
            assert sha(origin) == digest, path
            target = workspace / path
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(origin, target)
            assert sha(target) == digest, path
        environment = dict(os.environ, UseMicrosoftTestingPlatformRunner="true", NuGetAudit="false",
                           NO_COLOR="1", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                           TESTINGPLATFORM_TELEMETRY_OPTOUT="1",
                           CustomAfterMicrosoftCommonTargets=str(workspace / MUTATION.relative_to(ROOT) /
                                                               "test-assembly-identity.targets"))
        build = stage("build", ["dotnet", "build", PROJECT, "--configuration", "Release", "--source",
                                str(Path.home() / ".nuget/packages")], workspace, environment, 120)
        result = {"build": build, "snapshotSha256": sha(snapshot), "snapshotInputs": len(manifest),
                  "probeSha256": sha(PROBE), "sdk": "10.0.111", "runtime": versions,
                  "scope": "Pristine execution only. No mutant was built or run.",
                  "selectedTest": METHOD}
        if build["exitCode"] == 0:
            assembly = workspace / "Products.Api.Tests/bin/Release/net10.0/Products.Api.Tests.dll"
            product = workspace / "Products.Api/bin/Release/net10.0/Products.Api.dll"
            test_copy = assembly.with_name("Products.Api.dll")
            before = sha(product)
            assert sha(test_copy) == before
            for name in ("DOTNET_STARTUP_HOOKS", "CODEX_MUTATION_MODULE", "CODEX_MUTATION_TEST_ASSEMBLY"):
                assert name not in environment
            environment.update(DOTNET_STARTUP_HOOKS=str(PROBE), CODEX_MUTATION_MODULE="Products.Api",
                               CODEX_MUTATION_TEST_ASSEMBLY=str(assembly))
            test = stage("pristine", ["dotnet", str(assembly), "--filter-method", METHOD,
                                      "--results-directory", str(HERE), "--report-xunit-trx",
                                      "--report-xunit-trx-filename", "pristine.trx", "--no-ansi"],
                         workspace, environment, 120)
            result["test"] = test
            trx = HERE / "pristine.trx"
            if trx.exists():
                tree = ElementTree.parse(trx)
                result["rows"] = [{"name": item.get("testName"), "outcome": item.get("outcome")}
                                  for item in tree.findall(".//{*}UnitTestResult")]
                result["trxSha256"] = sha(trx)
            events = [json.loads(line.removeprefix("MUTATION-MODULE "))
                      for line in (HERE / test["log"]).read_text().splitlines()
                      if line.startswith("MUTATION-MODULE ")]
            result["loadedModuleEvents"] = events
            result["productionBuildSha256"] = before
            result["loadedModuleMatchesBuild"] = (len(events) == 1 and events[0]["sha256"] == before
                                                 and events[0]["path"] == str(test_copy)
                                                 and sha(product) == sha(test_copy) == before)
            result["parserEntry"] = "The selected HTTP test exercised conditional matching. No parser-entry event was emitted."
            assert all(sha(workspace / path) == digest for path, digest in manifest.items())
        (HERE / "results.json").write_text(json.dumps(result, indent=2) + "\n")
        print(json.dumps(result))


if __name__ == "__main__":
    main()
