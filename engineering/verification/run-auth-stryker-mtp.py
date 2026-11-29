"""Run the pinned Stryker authentication campaign on xUnit v3's MTP host."""

import argparse
import json
import os
import shutil
import subprocess
import tempfile
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stryker", type=Path, help="Installed dotnet-stryker 5.2.0 executable")
    parser.add_argument("evidence", type=Path)
    parser.add_argument("--workers", type=int, default=4)
    options = parser.parse_args()
    if options.workers < 1:
        parser.error("--workers must be at least one")
    stryker = options.stryker.resolve(strict=True)
    evidence = options.evidence.resolve()
    evidence.mkdir(parents=True)
    env = os.environ | {
        "UseMicrosoftTestingPlatformRunner": "true",
        "TESTINGPLATFORM_TELEMETRY_OPTOUT": "1",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
    }
    with tempfile.TemporaryDirectory(prefix="auth-stryker-mtp-") as directory:
        work = Path(directory) / "source"
        shutil.copytree(ROOT, work, ignore=shutil.ignore_patterns(
            ".git", ".vs", "bin", "obj", "TestResults", "stack-reports", "__pycache__"))
        project = work / "Products.Api.Tests"
        config = {
            "stryker-config": {
                "test-runner": "mtp",
                "coverage-analysis": "off",
                "disable-bail": True,
                "timeout-ratio": 3,
                "additional-timeout": 30000,
            },
        }
        (project / "stryker-auth.json").write_text(json.dumps(config), encoding="utf-8")
        command = [
            str(stryker), "--config-file", "stryker-auth.json", "--project", "Products.Api.csproj",
            "--configuration", "Release", "--mutate", "**/Authentication/*.cs", "--reporter", "Json",
            "--reporter", "Dots", "--output", str(evidence), "--concurrency", str(options.workers),
            "--break-on-initial-test-failure", "--skip-version-check", "--log-to-file", "--verbosity", "trace",
        ]
        (evidence / "invocation.json").write_text(json.dumps({"arguments": command, "config": config},
                                                            indent=2) + "\n", encoding="utf-8")
        print(f"Stryker trace and reports: {evidence}", flush=True)
        with (evidence / "console.log").open("wb") as console:
            result = subprocess.run(command, cwd=project, env=env, stdout=console,
                                    stderr=subprocess.STDOUT, check=False)
        raise SystemExit(result.returncode)


if __name__ == "__main__":
    main()
