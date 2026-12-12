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
READINESS = "products/azure-preview"
DELIVERY_READINESS = "products/azure-delivery"
PREVIEW_WORKFLOW = ".github/workflows/branch-preview.yml"
CI_WORKFLOW = ".github/workflows/ci.yml"
RELEASE_WORKFLOW = ".github/workflows/release.yml"
STANDING_PREVIEW_INPUTS = (PREVIEW_WORKFLOW, "scripts/hosted-preview.py", "scripts/Invoke-HostedAcceptance.ps1")
SANDBOX_CHECKS = {
    "verifyCiPackage", "stackReconciliation", "databaseBootstrap", "publishAndReadiness",
    "verifyPublishedCommit", "canaryAnonymousAccess",
}
DELIVERY_TEST_ROOTS = {("infra", "tests"), ("azure-stack-tool", "tests"), ("scripts", "tests")}


def delivery_sensitive(path):
    if path.parts[:2] in DELIVERY_TEST_ROOTS:
        return False
    return (path.suffix in {".bicep", ".bicepparam"}
            or path.parts[0] in {"infra", "azure-stack-tool"} and path.suffix not in {".md", ".html"}
            or path.parts[:2] == (".github", "workflows")
            or path.as_posix() in {"scripts/hosted-preview.py", "scripts/test-solution.py",
                                   "scripts/Invoke-HostedAcceptance.ps1"})


def deployment_scope(changed_paths):
    paths = []
    delivery_required = False
    for changed in changed_paths:
        path = PurePosixPath(changed)
        if delivery_sensitive(path):
            delivery_required = True
        else:
            paths.append(path)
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
              and path.parts[0] not in {"Products.Api.Tests", "Products.Architecture.Tests", "engineering"}
              and path.parts[:2] not in DELIVERY_TEST_ROOTS):
            return "unclassified", delivery_required
    if migration:
        return "migration", delivery_required
    return ("feature" if runtime else "documentation"), delivery_required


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


def changed_paths(repo, base, head, diff_filter=None):
    command = ["git", "-C", str(repo), "diff", "--name-only", "-z", "--no-renames"]
    if diff_filter:
        command.append("--diff-filter=" + diff_filter)
    result = subprocess.check_output(command + [base + "..." + head], text=True)
    return [path for path in result.split("\0") if path]


def read_cases(repo, head, paths):
    manifest = []
    for path in paths:
        raw = subprocess.check_output(["git", "-C", str(repo), "show", f"{head}:{path}"])
        if len(raw) > 16_384:
            raise ValueError("Hosted acceptance manifest exceeds the size limit.")
        requirements = subprocess.check_output(
            ["git", "-C", str(repo), "show", f"{head}:{PurePosixPath(path).parent}/requirements.md"], text=True)
        for case in validate_cases(json.loads(raw)):
            if not re.search(r"^##\s+" + re.escape(case["requirement"]) + r"(?:\s|$)", requirements, re.MULTILINE):
                raise ValueError(f"Unknown requirement {case['requirement']} in {path}.")
            manifest.append(case)
    return validate_cases(manifest)


def container_cases(repo, base, head):
    smoke = "engineering/PREVIEW-01-standing-preview/acceptance.json"
    manifests = {smoke}
    manifests.update(path for path in changed_paths(repo, base, head, "AM")
                     if re.fullmatch(r"engineering/[^/]+/acceptance\.json", path))
    return read_cases(repo, head, sorted(manifests))


def select(repo, base, head, include_migration=False):
    paths = changed_paths(repo, base, head)
    scope, delivery_required = deployment_scope(paths)
    manifest = []
    if scope == "feature" or (include_migration and scope == "migration"):
        manifest = read_cases(repo, head, acceptance_paths(paths, migration=scope == "migration"))
    return scope, manifest, delivery_required


def rebaseline_scope(scope):
    if scope != "feature":
        raise ValueError("Rebaselining requires a draft with unchanged migration files.")
    return "migration"


def review_evidence(evidence, number, request, run):
    head, base = request["head"]["sha"], request["base"]["sha"]
    if (str(evidence["pr"]), evidence["commit"], evidence["base"]) != (str(number), head, base):
        raise ValueError("The Azure evidence is stale or belongs to a different PR.")
    if evidence["workflowSha"] != run["head_sha"]:
        raise ValueError("The evidence workflow revision does not match the recorded run.")
    if evidence["scope"] == "documentation":
        return f"Azure application preview inapplicable for `{head}`. [Scope check]({run['html_url']})"
    if evidence["scope"] == "sandbox":
        if (run["event"] != "workflow_dispatch" or run["head_sha"] != base
                or not all(type(evidence.get(key)) is int and evidence[key] > 0
                           for key in ("canaryRun", "cleanupRun", "operator"))
                or not re.fullmatch(r"[a-f0-9]{64}", evidence.get("packageSha256") or "")):
            raise ValueError("The sandbox status requires trusted, current rehearsal evidence.")
        return f"Azure sandbox rehearsal passed for `{head}`. [Hosted evidence]({run['html_url']})"
    scope = evidence["scope"]
    checks = ("deployment", "acceptance", "storage", "disposal")
    digests = ("packageSha256", "stackPlanSha256", "baselineSqlSha256", "candidateSqlSha256")
    if "deliveryRequired" in evidence:
        if type(evidence["deliveryRequired"]) is not bool:
            raise ValueError("The delivery evidence requirement must be explicit.")
        if scope == "feature":
            checks = ("deployment", "acceptance", "schema")
            digests = ("packageSha256",)
            if any(evidence.get(key) not in {None, "", "skipped"} for key in ("storage", "disposal")):
                raise ValueError("The standing feature preview must not use a migration helper.")
        elif scope == "migration":
            checks += ("schema",)
    if (scope not in {"feature", "migration"}
            or any(evidence.get(key) != "success" for key in checks)
            or any(not re.fullmatch(r"[a-f0-9]{64}", evidence.get(key) or "") for key in digests)):
        raise ValueError("Azure verification is incomplete for the application change scope.")
    return (f"Azure verification passed for `{head}`. Package SHA-256 `{evidence['packageSha256']}`. "
            f"[Hosted evidence]({run['html_url']})")

def gh(*args):
    return subprocess.check_output(["gh", *args], text=True, encoding="utf-8").strip()


def api(repository, path, *args):
    return json.loads(gh("api", f"repos/{repository}/{path}", *args))


def run_evidence(repository, run_id, artifact, filename):
    with tempfile.TemporaryDirectory(prefix="products-azure-evidence-") as directory:
        gh("run", "download", str(run_id), "--repo", repository, "--name", artifact, "--dir", directory)
        return json.loads((Path(directory) / filename).read_text(encoding="utf-8-sig"))


def trusted_preview_run(repo, run):
    return (run["path"] == PREVIEW_WORKFLOW and run["head_branch"] == "main"
            and (run.get("head_repository") or {}).get("full_name") == repo)


def require_maintainer(repo, actor):
    login = actor.get("login", "")
    if actor.get("type") != "User" or not re.fullmatch(r"[A-Za-z0-9-]+", login):
        raise ValueError("Sandbox evidence must be dispatched by a repository maintainer.")
    member = api(repo, f"collaborators/{login}/permission")
    if member["role_name"] not in {"admin", "maintain"} or member["user"]["id"] != actor["id"]:
        raise ValueError("Sandbox evidence must be dispatched by a repository maintainer.")


def require_dispatched_run(repo, run, branch):
    if (run["path"], run["event"], run["head_branch"], run["run_attempt"], run["conclusion"],
            (run.get("head_repository") or {}).get("full_name")) != (
            CI_WORKFLOW, "workflow_dispatch", branch, 1, "success", repo):
        raise ValueError("Expected a successful first dispatch in the designated repository and branch.")
    for actor in (run["actor"], run["triggering_actor"]):
        require_maintainer(repo, actor)


def require_job(repo, run_id, job_name, required_steps):
    jobs = api(repo, f"actions/runs/{run_id}/attempts/1/jobs?per_page=100")["jobs"]
    matches = [job for job in jobs if job["name"] == job_name]
    if (len(matches) != 1 or matches[0]["conclusion"] != "success"
            or not required_steps <= {step["name"] for step in matches[0]["steps"]
                                      if step["conclusion"] == "success"}):
        raise ValueError(f"Missing successful GitHub job or required steps for {job_name}.")


def delivery_tree(repo, revision):
    root = api(repo, f"git/commits/{revision}")["tree"]["sha"]
    entries = api(repo, f"git/trees/{root}")["tree"]
    directories = {entry["path"]: entry["sha"] for entry in entries if entry["type"] == "tree"}
    return directories["infra"], directories["azure-stack-tool"]


def check_sandbox_report(report, number, head, base, run_id):
    if ((report["canaryDraft"], report["expectedCommit"], report["canaryBaseSha"], report["ciRunId"],
         report["ciTriggerAttempt"], report["ciArtifactAttempt"]) != (str(number), head, base, str(run_id), "1", "1")
            or not re.fullmatch(r"[1-9][0-9]*", report.get("ciArtifactId") or "")
            or not re.fullmatch(r"[a-f0-9]{64}", report.get("packageSha256") or "")
            or any(report.get(check) != "success" for check in SANDBOX_CHECKS)):
        raise ValueError("Sandbox release evidence is incomplete or does not match the current draft and run.")


def check_delivery_advisory(observed, number, head, base):
    if ((str(observed["pr"]), observed["commit"], observed["base"], observed["workflowSha"]) !=
            (str(number), head, base, base)
            or observed.get("rebaseline") is True
            or (observed.get("deliveryRequired") is not True
                and not ("deliveryRequired" not in observed and observed["scope"] == "infrastructure"))):
        raise ValueError("The trusted advisory does not classify the current draft as needing a sandbox.")


def sandbox(repo, number, advisory_id, canary_id, cleanup_id, output):
    if len({advisory_id, canary_id, cleanup_id}) != 3 or min(number, advisory_id, canary_id, cleanup_id) < 1:
        raise ValueError("Provide positive and distinct run IDs for the draft.")
    request = api(repo, f"pulls/{number}")
    head, base = request["head"]["sha"], request["base"]["sha"]
    if (request["state"] != "open" or not request["draft"] or request["base"]["ref"] != "main"
            or request["head"]["repo"]["full_name"] != repo or request["base"]["repo"]["full_name"] != repo
            or base != os.environ["GITHUB_SHA"] or api(repo, "git/ref/heads/main")["object"]["sha"] != base):
        raise ValueError("Sandbox evidence requires a current open same-repository draft against main.")
    operator = api(repo, f"actions/runs/{os.environ['GITHUB_RUN_ID']}")
    for actor in (operator["actor"], operator["triggering_actor"]):
        require_maintainer(repo, actor)

    advisory = api(repo, f"actions/runs/{advisory_id}")
    if (not trusted_preview_run(repo, advisory) or advisory["head_sha"] != base
            or advisory["event"] != "workflow_run" or advisory["conclusion"] not in {"success", "failure"}):
        raise ValueError("Expected the completed trusted delivery advisory for the current base.")
    observed = run_evidence(repo, advisory_id, "products-preview-checks", "preview-evidence.json")
    check_delivery_advisory(observed, number, head, base)

    canary = api(repo, f"actions/runs/{canary_id}")
    require_dispatched_run(repo, canary, request["head"]["ref"])
    references = canary.get("referenced_workflows") or []
    if canary["head_sha"] != head or not any(
        entry["sha"] == head and entry["path"] == f"{repo}/{RELEASE_WORKFLOW}@{head}" for entry in references
    ):
        raise ValueError("The canary did not invoke the release workflow for the exact draft head.")
    release_blobs = [api(repo, f"contents/{RELEASE_WORKFLOW}?ref={revision}")["sha"] for revision in (head, base)]
    if release_blobs[0] != release_blobs[1] or delivery_tree(repo, head) != delivery_tree(repo, base):
        raise ValueError("The release workflow and deployment inputs must match the trusted main revision.")
    for path in STANDING_PREVIEW_INPUTS:
        if api(repo, f"contents/{path}?ref={head}")["sha"] != api(repo, f"contents/{path}?ref={base}")["sha"]:
            raise ValueError("A release sandbox cannot qualify a changed standing preview workflow or runner.")
    require_job(repo, canary_id, "Rehearse Azure delivery in the sandbox / release", {
        "Check and reconcile the Azure application stack", "Wait for the private PostgreSQL role bootstrap",
        "Deploy and verify PostgreSQL-backed readiness", "Verify the published API commit",
        "Verify the sandbox rejects anonymous product access",
    })
    require_job(repo, canary_id, "Rehearse Azure delivery in the sandbox / Verify live workbook telemetry",
                {"Verify fresh API and PostgreSQL workbook telemetry"})
    report = run_evidence(repo, canary_id, "products-release-test-results", "live-checks.json")
    check_sandbox_report(report, number, head, base, canary_id)

    cleanup = api(repo, f"actions/runs/{cleanup_id}")
    require_dispatched_run(repo, cleanup, "ci/azure-canary-pilot-cleanup")
    cleanup_ref = api(repo, "git/ref/heads/ci/azure-canary-pilot-cleanup")["object"]["sha"]
    if (cleanup["head_sha"] != cleanup_ref or cleanup["run_started_at"] < canary["run_started_at"]
            or cleanup["updated_at"] < canary["updated_at"]):
        raise ValueError("Cleanup must use the current cleanup revision and complete after the designated canary.")
    require_job(repo, cleanup_id, "cleanup", {
        "Admit the exact pilot designated by the operator", "Delete and verify only the tagged pilot resource groups",
    })

    evidence = {"pr": str(number), "commit": head, "base": base, "workflowSha": base, "scope": "sandbox",
                "canaryRun": canary_id, "cleanupRun": cleanup_id, "operator": operator["triggering_actor"]["id"],
                "packageSha256": report["packageSha256"]}
    output.write_text(json.dumps(evidence), encoding="utf-8")
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as results:
        print(f"head={head}\nbase={base}", file=results)


def review(number, sandbox_only=False):
    repo = os.environ.get("GITHUB_REPOSITORY") or gh("repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner")
    request = api(repo, f"pulls/{number}")
    if request["state"] != "open" or request["base"]["ref"] != "main":
        raise ValueError("Hosted review applies to an open PR targeting main.")
    sha = request["head"]["sha"]
    combined = api(repo, f"commits/{sha}/status")
    context = DELIVERY_READINESS if sandbox_only else READINESS
    status = next((item for item in combined["statuses"] if item["context"] == context), None)
    if sandbox_only and status is None:
        status = next((item for item in combined["statuses"] if item["context"] == READINESS), None)
    if not status or status["state"] != "success":
        raise ValueError("The current commit has no successful Azure readiness status.")
    match = re.fullmatch(rf"https://github\.com/{re.escape(repo)}/actions/runs/([0-9]+)", status["target_url"] or "")
    if not match:
        raise ValueError("The readiness status does not reference a run in this repository.")
    run_id = match.group(1)
    run = api(repo, f"actions/runs/{run_id}")
    if (not trusted_preview_run(repo, run) or run["event"] not in {"workflow_run", "workflow_dispatch"}
            or run["conclusion"] != "success"):
        raise ValueError("The linked run must be the successful trusted preview workflow from main.")
    if sandbox_only != (run["event"] == "workflow_dispatch"):
        raise ValueError("The status does not reference the required application preview or delivery publisher.")
    if run["event"] == "workflow_dispatch":
        if run["run_attempt"] != 1:
            raise ValueError("The sandbox status must reference its original publisher attempt.")
        require_job(repo, run_id, "sandbox-readiness", {"Record Azure sandbox readiness on the tested commit"})
    evidence = run_evidence(repo, run_id, "products-preview-checks", "preview-evidence.json")
    if (evidence["scope"] == "sandbox") != (run["event"] == "workflow_dispatch"):
        raise ValueError("The evidence scope does not match the trusted preview trigger.")
    return review_evidence(evidence, number, request, run)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    subcommands = parser.add_subparsers(dest="command", required=True)
    selector = subcommands.add_parser("select")
    selector.add_argument("repo", type=Path)
    selector.add_argument("base")
    selector.add_argument("head")
    selector.add_argument("--include-migration", action="store_true")
    selector.add_argument("--rebaseline", action="store_true")
    containers = subcommands.add_parser("container-cases")
    containers.add_argument("repo", type=Path)
    containers.add_argument("base")
    containers.add_argument("head")
    reviewer = subcommands.add_parser("review")
    reviewer.add_argument("pr", type=int)
    reviewer.add_argument("--sandbox-only", action="store_true")
    sandbox_record = subcommands.add_parser("sandbox")
    for name in ("pr", "advisory_run", "canary_run", "cleanup_run"):
        sandbox_record.add_argument(name, type=int)
    sandbox_record.add_argument("output", type=Path)
    args = parser.parse_args()
    if args.command == "container-cases":
        try:
            print(json.dumps(container_cases(args.repo, args.base, args.head), separators=(",", ":")))
            return 0
        except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
            parser.exit(1, f"Container acceptance: {error}\n")
    if args.command in {"review", "sandbox"}:
        try:
            if args.command == "review":
                print(review(args.pr, args.sandbox_only))
            else:
                sandbox(os.environ["GITHUB_REPOSITORY"], args.pr, args.advisory_run, args.canary_run,
                        args.cleanup_run, args.output)
            return 0
        except (ValueError, TypeError, KeyError, OSError, subprocess.CalledProcessError) as error:
            parser.exit(1, f"Azure preview readiness: {error}\n")
    if args.command == "select":
        scope, manifest, delivery_required = select(args.repo, args.base, args.head, include_migration=args.include_migration)
        if args.rebaseline:
            scope = rebaseline_scope(scope)
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print(f"scope={scope}", file=output)
            print(f"delivery_required={str(delivery_required).lower()}", file=output)
            print(f"cases={json.dumps(manifest, separators=(',', ':'))}", file=output)
        return 0

if __name__ == "__main__":
    raise SystemExit(main())
