"""Run every solution test project with a distinct native TRX report."""

import argparse
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
API = "Products.Api.Tests/Products.Api.Tests.csproj"
ARCHITECTURE = "Products.Architecture.Tests/Products.Architecture.Tests.csproj"
REPORT_NAMES = {API: "api.trx", ARCHITECTURE: "architecture.trx"}


def has_executed_tests(report):
    try:
        counters = ET.parse(report).find("./{*}ResultSummary/{*}Counters")
        return counters is not None and int(counters.get("executed", "0")) > 0
    except (OSError, ET.ParseError, ValueError):
        return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--checkout", type=Path, default=ROOT, help="Checkout containing Products.slnx.")
    parser.add_argument("--results-directory", required=True, type=Path)
    parser.add_argument("--no-build", action="store_true")
    parser.add_argument("--coverage", action="store_true", help="Collect coverage for the API suite.")
    parser.add_argument("--github-output", type=Path, help="Record the API suite outcome for AUTH-01 reporting.")
    args = parser.parse_args()
    checkout = args.checkout.resolve()
    results = args.results_directory.resolve()
    results.mkdir(parents=True, exist_ok=True)

    solution = ET.parse(checkout / "Products.slnx")
    projects = [
        path
        for project in solution.iter("Project")
        if (path := project.attrib["Path"].replace("\\", "/")).endswith(".Tests.csproj")
    ]
    missing = REPORT_NAMES.keys() - set(projects)
    if missing:
        parser.error(f"Required test projects missing from the solution: {', '.join(sorted(missing))}")
    reports = {project: REPORT_NAMES.get(project, f"{Path(project).stem}.trx") for project in projects}
    if len(set(name.casefold() for name in reports.values())) != len(projects):
        parser.error("Solution test projects must have distinct TRX report names.")

    failed = False
    for project, name in reports.items():
        report = results / name
        report.unlink(missing_ok=True)
        command = [
            "dotnet", "test", project, "--configuration", "Release",
            "--logger", f"trx;LogFileName={name}", "--results-directory", str(results),
        ]
        if args.no_build:
            command.append("--no-build")
        if args.coverage and project == API:
            command.extend(["--settings", "Products.Api.Tests/coverage.runsettings", "--collect", "XPlat Code Coverage"])
        outcome = subprocess.run(command, cwd=checkout, check=False)
        passed = outcome.returncode == 0 and has_executed_tests(report)
        if project == API and args.github_output:
            with args.github_output.open("a", encoding="utf-8") as outputs:
                outputs.write(f"api-result={'success' if passed else 'failure'}\n")
        if not passed:
            print(f"{project} failed or did not produce a TRX with executed tests.", flush=True)
            failed = True
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
