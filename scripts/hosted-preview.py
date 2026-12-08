"""Select and run declarative product acceptance cases with the trusted preview runner."""

import argparse
import json
import os
import re
import subprocess
import tempfile
from pathlib import Path, PurePosixPath


IDENTIFIER = re.compile(r"[A-Z][A-Z0-9-]{2,63}")
METHODS = {"create": "POST", "read": "GET", "update": "PUT", "delete": "DELETE"}
MAX_CASES = 12
MIGRATION_WORKFLOW = ".github/workflows/attest-azure-migration.yml"
MIGRATION_ARTIFACT = "products-migration-rehearsal"
READINESS = "products/azure-preview"


def deployment_scope(paths):
    paths = [PurePosixPath(path) for path in paths]
    if any(path.suffix in {".bicep", ".bicepparam"}
           or path.parts[0] in {"infra", "azure-stack-tool"} and path.suffix not in {".md", ".html"}
           or path.parts[:2] == (".github", "workflows")
           or path.as_posix() in {"scripts/hosted-preview.py", "scripts/test-solution.py"}
           for path in paths):
        return "infrastructure"
    migration = any(path.parts[:1] == ("Products.Api",) and "Migrations" in path.parts for path in paths)
    build_files = {"global.json", "Directory.Build.props", "Directory.Build.targets",
                   "Directory.Packages.props", "Products.slnx", "NuGet.config"}
    runtime = False
    for path in paths:
        if path.name in build_files or (path.parts[0] == "Products.Api" and path.suffix not in {".md", ".http"}):
            runtime = True
        elif migration and path.as_posix() == ".gitattributes":
            continue
        elif (path.suffix not in {".md", ".html", ".http", ".c4"}
              and path.parts[0] not in {"Products.Api.Tests", "Products.Architecture.Tests", "engineering"}):
            return "unclassified"
    if migration:
        return "migration"
    return "feature" if runtime else "documentation"


def acceptance_paths(paths, migration=False):
    feature_files = r"requirements\.md|acceptance\.json"
    if not migration:
        feature_files += r"|verification\.md"
    features = {
        PurePosixPath(path).parent for path in paths
        if re.fullmatch(rf"engineering/[^/]+/({feature_files})", path)
        and not path.startswith("engineering/verification/")
    }
    manifests = sorted((feature / "acceptance.json").as_posix() for feature in features)
    if not manifests or any(path not in paths for path in manifests):
        raise ValueError("Update acceptance.json alongside requirements or verification for each feature being rehearsed.")
    return manifests


def validate_cases(cases):
    if not isinstance(cases, list) or not 1 <= len(cases) <= MAX_CASES:
        raise ValueError(f"Provide 1 to {MAX_CASES} hosted acceptance cases.")
    ids = set()
    for case in cases:
        if not isinstance(case, dict) or set(case) != {"id", "requirement", "steps"}:
            raise ValueError("A case must contain id, requirement and steps.")
        if any(not isinstance(case[key], str) or not IDENTIFIER.fullmatch(case[key])
               for key in ("id", "requirement")) or case["id"] in ids:
            raise ValueError("Case and requirement IDs must be portable and case IDs must be unique.")
        ids.add(case["id"])
        steps = case["steps"]
        if not isinstance(steps, list) or not 2 <= len(steps) <= 12:
            raise ValueError("Each case requires fixture creation and at least one assertion, up to 12 steps.")
        for index, step in enumerate(steps):
            if not isinstance(step, dict) or set(step) - {"action", "status", "anonymous", "precondition"}:
                raise ValueError("Unsupported hosted request field.")
            action, status = step.get("action"), step.get("status")
            if (not isinstance(action, str) or action not in METHODS or type(status) is not int
                    or status // 100 not in (2, 4)):
                raise ValueError("Specify a product action and a single expected 2xx or 4xx HTTP status.")
            if type(step.get("anonymous", False)) is not bool:
                raise ValueError("anonymous must be a Boolean.")
            if "precondition" in step and (action not in {"update", "delete"} or
                                           step["precondition"] not in ("current", "stale")):
                raise ValueError("Use current or stale preconditions only on updates and deletes.")
            if index == 0:
                if step != {"action": "create", "status": 201}:
                    raise ValueError("Start each case by creating its own authenticated fixture.")
            elif action == "create":
                raise ValueError("Each case may create only one fixture.")
            if index == 1 and step != {"action": "read", "status": 200}:
                raise ValueError("Read back the authenticated fixture before any other operation.")
    return cases


def select(repo, base, head, include_migration=False):
    result = subprocess.check_output(
        ["git", "-C", str(repo), "diff", "--name-only", "-z", "--no-renames", base + "..." + head], text=True)
    paths = [path for path in result.split("\0") if path]
    scope = deployment_scope(paths)
    manifest = []
    if scope == "feature" or (include_migration and scope == "migration"):
        for path in acceptance_paths(paths, migration=scope == "migration"):
            raw = subprocess.check_output(["git", "-C", str(repo), "show", f"{head}:{path}"])
            if len(raw) > 16_384:
                raise ValueError("Hosted acceptance manifest exceeds the size limit.")
            requirements = subprocess.check_output(
                ["git", "-C", str(repo), "show", f"{head}:{PurePosixPath(path).parent}/requirements.md"], text=True)
            for case in validate_cases(json.loads(raw)):
                if not re.search(r"^##\s+" + re.escape(case["requirement"]) + r"(?:\s|$)", requirements, re.MULTILINE):
                    raise ValueError(f"Unknown requirement {case['requirement']} in {path}.")
                manifest.append(case)
        validate_cases(manifest)
    return scope, manifest


def review_evidence(evidence, number, request, run):
    head, base = request["head"]["sha"], request["base"]["sha"]
    if (str(evidence["pr"]), evidence["commit"], evidence["base"]) != (str(number), head, base):
        raise ValueError("The Azure evidence is stale or belongs to a different PR.")
    if evidence["workflowSha"] != run["head_sha"]:
        raise ValueError("The evidence workflow revision does not match the recorded run.")
    if evidence["scope"] == "documentation":
        return f"Azure deployment inapplicable for `{head}`. [Scope check]({run['html_url']})"
    if evidence["scope"] == "migration":
        if (any(evidence.get(key) != "success" for key in ("deployment", "acceptance", "storage", "disposal"))
                or any(not re.fullmatch(r"[a-f0-9]{64}", evidence.get(key) or "") for key in
                       ("packageSha256", "stackPlanSha256", "baselineSqlSha256", "candidateSqlSha256"))):
            raise ValueError("The Azure migration rehearsal, acceptance, restoration and disposal must pass.")
        return (f"Azure migration rehearsal and disposal passed for `{head}`. "
                f"[Hosted evidence]({run['html_url']})")
    if (evidence["scope"] != "feature"
            or any(evidence[key] != "success" for key in ("deployment", "acceptance"))
            or not re.fullmatch(r"[a-f0-9]{64}", evidence["packageSha256"])):
        raise ValueError("The Azure deployment and feature acceptance must pass.")
    return (f"Azure preview and feature acceptance passed for `{head}`. "
            f"Package SHA-256 `{evidence['packageSha256']}`. [Hosted evidence]({run['html_url']})")


def trusted_rehearsal_run(run, repository, owner_id):
    return (run.get("path") == MIGRATION_WORKFLOW and run.get("event") == "workflow_dispatch"
            and run.get("head_branch") == "main" and run.get("conclusion") == "success"
            and run.get("status") == "completed" and run.get("run_attempt") == 1
            and (run.get("head_repository") or {}).get("full_name") == repository
            and (run.get("actor") or {}).get("id") == owner_id)


def gh(*args):
    return subprocess.check_output(["gh", *args], text=True, encoding="utf-8").strip()


def api(repository, path, *args):
    return json.loads(gh("api", f"repos/{repository}/{path}", *args))


def run_evidence(repository, run_id, artifact, filename):
    with tempfile.TemporaryDirectory(prefix="products-azure-evidence-") as directory:
        gh("run", "download", str(run_id), "--repo", repository, "--name", artifact, "--dir", directory)
        return json.loads((Path(directory) / filename).read_text(encoding="utf-8-sig"))


def rehearsal_evidence(repository, run_id):
    run = api(repository, f"actions/runs/{run_id}")
    details = json.loads(gh("api", f"repos/{repository}"))
    if details["owner"]["type"] != "User" or not trusted_rehearsal_run(run, repository, details["owner"]["id"]):
        raise ValueError("The evidence must come from the completed main workflow dispatched by the repository owner.")
    main = api(repository, "git/ref/heads/main")["object"]["sha"]
    if api(repository, f"compare/{run['head_sha']}...{main}")["status"] not in {"identical", "ahead"}:
        raise ValueError("The recorded attestation workflow revision must be on main.")
    evidence = run_evidence(repository, run_id, MIGRATION_ARTIFACT, "rehearsal-evidence.json")
    if evidence["workflowSha"] != run["head_sha"]:
        raise ValueError("The rehearsal evidence does not match the recorded workflow revision.")
    return evidence["receipt"], run


def review(number):
    repo = os.environ.get("GITHUB_REPOSITORY") or gh("repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner")
    request = api(repo, f"pulls/{number}")
    if request["state"] != "open" or request["base"]["ref"] != "main":
        raise ValueError("Hosted review applies to an open PR targeting main.")
    sha = request["head"]["sha"]
    combined = api(repo, f"commits/{sha}/status")
    status = next((item for item in combined["statuses"] if item["context"] == READINESS), None)
    if not status or status["state"] != "success":
        raise ValueError("The current commit has no successful Azure readiness status.")
    match = re.fullmatch(rf"https://github\.com/{re.escape(repo)}/actions/runs/([0-9]+)", status["target_url"] or "")
    if not match:
        raise ValueError("The readiness status does not reference a run in this repository.")
    run_id = match.group(1)
    run = api(repo, f"actions/runs/{run_id}")
    if run["path"] == MIGRATION_WORKFLOW:
        receipt, run = rehearsal_evidence(repo, run_id)
        if (receipt["pr"], receipt["head"], receipt["base"]) != (
                request["number"], request["head"]["sha"], request["base"]["sha"]):
            raise ValueError("The historical rehearsal evidence is stale.")
        return (f"Azure migration rehearsal attested for `{sha}`. Package SHA-256 `{receipt['packageSha256']}`. "
                f"[Hosted evidence]({run['html_url']})")
    if (run["path"] != ".github/workflows/branch-preview.yml" or run["head_branch"] != "main"
            or run["event"] != "workflow_run" or run["conclusion"] != "success"):
        raise ValueError("The linked run must be the successful trusted preview workflow from main.")
    evidence = run_evidence(repo, run_id, "products-preview-checks", "preview-evidence.json")
    return review_evidence(evidence, number, request, run)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    subcommands = parser.add_subparsers(dest="command", required=True)
    selector = subcommands.add_parser("select")
    selector.add_argument("repo", type=Path)
    selector.add_argument("base")
    selector.add_argument("head")
    selector.add_argument("--include-migration", action="store_true")
    reviewer = subcommands.add_parser("review")
    reviewer.add_argument("pr", type=int)
    args = parser.parse_args()
    if args.command == "review":
        try:
            print(review(args.pr))
            return 0
        except (ValueError, TypeError, KeyError, OSError, subprocess.CalledProcessError) as error:
            parser.exit(1, f"Azure preview readiness: {error}\n")
    if args.command == "select":
        scope, manifest = select(args.repo, args.base, args.head, include_migration=args.include_migration)
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print(f"scope={scope}", file=output)
            print(f"cases={json.dumps(manifest, separators=(',', ':'))}", file=output)
        return 0

if __name__ == "__main__":
    raise SystemExit(main())
