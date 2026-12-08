"""Select and run declarative product acceptance cases with the trusted preview runner."""

import argparse
import hashlib
import json
import os
import re
import subprocess
import tempfile
from pathlib import Path, PurePosixPath
from urllib.error import HTTPError, URLError
from urllib.request import HTTPRedirectHandler, Request, build_opener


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


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def make_request(endpoint, key):
    if not re.fullmatch(r"https://app-products-dev-[a-z0-9]+-preview\.azurewebsites\.net", endpoint):
        raise ValueError("Hosted acceptance requires the designated dev preview slot.")
    if not re.fullmatch(r"[a-fA-F0-9]{64}", key):
        raise ValueError("Configure the dedicated preview probe key.")
    opener = build_opener(NoRedirect())

    def send(method, path, authenticated, tag, body):
        headers = {"Accept": "application/json"}
        if authenticated:
            headers["X-API-Key"] = key
        if tag:
            headers["If-Match"] = tag
        payload = None
        if body is not None:
            headers["Content-Type"] = "application/json"
            payload = json.dumps(body).encode()
        try:
            response = opener.open(Request(endpoint + path, payload, headers, method=method), timeout=10)
        except HTTPError as error:
            response = error
        with response:
            result = None
            if response.status in (200, 201):
                result = json.loads(response.read(65_536))
            return response.status, result, {"etag": response.headers.get("ETag")}

    return send


def run_case(case, request, name):
    fixture_id = current_tag = stale_tag = None
    expected_price = 1
    steps = []
    for step in case["steps"]:
        action, expected = step["action"], step["status"]
        row = {"action": action, "expected": expected, "observed": "Skipped", "passed": False}
        steps.append(row)
        path = "/api/products" if action == "create" else f"/api/products/{fixture_id}"
        tag_name = step.get("precondition")
        tag = {"current": current_tag, "stale": stale_tag}.get(tag_name)
        if tag_name and not tag:
            row["observed"] = "Required ETag unavailable"
            break
        body = {"name": name, "price": 1 if action == "create" else 2} if action in ("create", "update") else None
        try:
            status, data, headers = request(METHODS[action], path, not step.get("anonymous", False), tag, body)
        except (URLError, OSError, ValueError):
            row["observed"] = "Request failed or returned invalid JSON"
            break
        row["observed"] = status
        if status != expected:
            break
        if action == "create":
            fixture_id = data.get("id") if isinstance(data, dict) else None
            if type(fixture_id) is not int or fixture_id <= 0:
                row["observed"] = "Invalid fixture identifier"
                break
        elif action == "read" and status == 200:
            if not isinstance(data, dict) or (data.get("id"), data.get("name"), data.get("price")) != (fixture_id, name, expected_price):
                row["observed"] = "Fixture contents differ"
                break
            tag = headers.get("etag")
            if tag and re.fullmatch(r'"[!#-~]{1,128}"', tag) and tag != current_tag:
                stale_tag, current_tag = current_tag, tag
        elif action == "update" and 200 <= status < 300:
            expected_price = 2
        row["passed"] = True
    for step in case["steps"][len(steps):]:
        steps.append({"action": step["action"], "expected": step["status"], "observed": "Skipped", "passed": False})
    return {"id": case["id"], "requirement": case["requirement"], "steps": steps}


def review_evidence(evidence, number, request, run):
    head, base = request["head"]["sha"], request["base"]["sha"]
    if (str(evidence["pr"]), evidence["commit"], evidence["base"]) != (str(number), head, base):
        raise ValueError("The Azure evidence is stale or belongs to a different PR.")
    if evidence["workflowSha"] != run["head_sha"]:
        raise ValueError("The evidence workflow revision does not match the recorded run.")
    if evidence["scope"] == "documentation":
        return f"Azure deployment inapplicable for `{head}`. [Scope check]({run['html_url']})"
    if (evidence["scope"] != "feature"
            or any(evidence[key] != "success" for key in ("deployment", "acceptance"))
            or not re.fullmatch(r"[a-f0-9]{64}", evidence["packageSha256"])):
        raise ValueError("The Azure deployment and feature acceptance must pass.")
    return (f"Azure preview and feature acceptance passed for `{head}`. "
            f"Package SHA-256 `{evidence['packageSha256']}`. [Hosted evidence]({run['html_url']})")


def manifest_digest(cases):
    canonical = json.dumps(cases, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(canonical).hexdigest()


def validate_receipt(receipt, request, repository):
    outcomes = dict.fromkeys(("migrations", "hostedChecks", "storageChecks", "restoration", "cleanup"), "Passed")
    fields = {"pr", "head", "base", "approval", "packageSha256", "sqlSha256", "endpoint", "database", "currentDraft"}
    if (not isinstance(receipt, dict) or set(receipt) != fields | outcomes.keys()
            or type(receipt["pr"]) is not int or receipt["pr"] < 1
            or (receipt["pr"], receipt["head"], receipt["base"]) !=
            (request["number"], request["head"]["sha"], request["base"]["sha"])
            or request["state"] != "open" or request["base"]["ref"] != "main"
            or request["head"]["repo"]["full_name"] != repository):
        raise ValueError("The rehearsal must match the current same-repository PR and main base.")
    for fields, pattern in (
            (("head", "base"), r"[a-f0-9]{40}"),
            (("approval", "packageSha256", "sqlSha256"), r"[a-f0-9]{64}"),
            (("endpoint",), r"https://app-products-dev-[a-z0-9]+-preview\.azurewebsites\.net"),
            (("database",), rf"products_pr{receipt['pr']}_{request['head']['sha'][:8]}")):
        if any(not isinstance(receipt[field], str) or not re.fullmatch(pattern, receipt[field]) for field in fields):
            raise ValueError("The rehearsal receipt has an invalid target, revision or digest.")
    if receipt["currentDraft"] != "Verified" or any(receipt[key] != value for key, value in outcomes.items()):
        raise ValueError("Migration, hosted checks, storage, restoration and cleanup must all pass.")


def verify_rehearsal(packet, request, ci, cases, repository):
    if not isinstance(packet, dict) or set(packet) != {"receipt", "cases", "manifestSha256"}:
        raise ValueError("Supply the rehearsal receipt, HTTP results and acceptance manifest digest.")
    receipt = packet["receipt"]
    validate_receipt(receipt, request, repository)
    if not request["draft"]:
        raise ValueError("Register rehearsal evidence while the feature PR is a draft.")
    if (ci["path"] != ".github/workflows/ci.yml" or ci["event"] != "pull_request"
            or ci["conclusion"] != "success" or ci["head_sha"] != receipt["head"]
            or ci["head_repository"]["full_name"] != repository
            or not any((item["number"], item["head"]["sha"], item["base"]["sha"]) ==
                       (receipt["pr"], receipt["head"], receipt["base"]) for item in ci["pull_requests"])):
        raise ValueError("Main CI must have passed for the exact PR head and base.")
    validate_cases(cases)
    if packet["manifestSha256"] != manifest_digest(cases):
        raise ValueError("The result must use the exact committed acceptance manifest.")
    results = packet["cases"]
    if (not isinstance(results, list) or len(results) != len(cases)
            or any(not isinstance(result, dict) or set(result) != {"id", "requirement", "steps"}
                   for result in results)):
        raise ValueError("The results must include every committed acceptance case.")
    for case, result in zip(cases, results):
        if ((case["id"], case["requirement"]) != (result["id"], result["requirement"])
                or not isinstance(result["steps"], list) or len(result["steps"]) != len(case["steps"])):
            raise ValueError("The results must match every committed case and step in order.")
        for expected, observed in zip(case["steps"], result["steps"]):
            if (not isinstance(observed, dict) or type(observed.get("observed")) is not int
                    or type(observed.get("expected")) is not int or observed.get("passed") is not True
                    or observed != {"action": expected["action"], "expected": expected["status"],
                                    "observed": expected["status"], "passed": True}):
                raise ValueError("All committed Azure HTTP steps must pass with the expected status.")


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


def publish_rehearsal(repository, run_id):
    receipt, run = rehearsal_evidence(repository, run_id)
    number = receipt["pr"]
    if type(number) is not int or number < 1:
        raise ValueError("Invalid rehearsal PR number.")
    request = api(repository, f"pulls/{number}")
    validate_receipt(receipt, request, repository)
    gh("api", "--method", "POST", f"repos/{repository}/statuses/{receipt['head']}",
       "-f", "state=success", "-f", f"context={READINESS}",
       "-f", "description=Verified Azure migration rehearsal", "-f", f"target_url={run['html_url']}")


def review(number, migration_only=False):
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
        validate_receipt(receipt, request, repo)
        return (f"Azure migration rehearsal attested for `{sha}`. Package SHA-256 `{receipt['packageSha256']}`. "
                f"[Hosted evidence]({run['html_url']})")
    if migration_only:
        raise ValueError("The current status is not backed by a verified Azure migration rehearsal.")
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
    runner = subcommands.add_parser("run")
    runner.add_argument("output", type=Path)
    reviewer = subcommands.add_parser("review")
    reviewer.add_argument("pr", type=int)
    migration_reviewer = subcommands.add_parser("review-migration")
    migration_reviewer.add_argument("pr", type=int)
    packet = subcommands.add_parser("rehearsal-packet")
    packet.add_argument("repo", type=Path)
    packet.add_argument("receipt", type=Path)
    packet.add_argument("results", type=Path)
    packet.add_argument("output", type=Path)
    attester = subcommands.add_parser("attest-rehearsal")
    attester.add_argument("candidate", type=Path)
    attester.add_argument("pr", type=int)
    attester.add_argument("ci_run", type=int)
    attester.add_argument("output", type=Path)
    publisher = subcommands.add_parser("publish-rehearsal")
    publisher.add_argument("run_id", type=int)
    args = parser.parse_args()
    try:
        if args.command in ("review", "review-migration"):
            print(review(args.pr, migration_only=args.command == "review-migration"))
            return 0
        if args.command == "rehearsal-packet":
            receipt = json.loads(args.receipt.read_text(encoding="utf-8-sig"))
            if any(not isinstance(receipt[key], str) or not re.fullmatch(r"[a-f0-9]{40}", receipt[key])
                   for key in ("head", "base")):
                raise ValueError("The rehearsal receipt must contain full Git commit hashes.")
            scope, cases = select(args.repo, receipt["base"], receipt["head"], include_migration=True)
            if scope != "migration":
                raise ValueError("The Git diff must be scoped to a migration rehearsal.")
            packet = {"receipt": receipt, "manifestSha256": manifest_digest(cases),
                      "cases": json.loads(args.results.read_text(encoding="utf-8-sig"))}
            args.output.write_text(json.dumps(packet, separators=(",", ":")) + "\n", encoding="utf-8")
            return 0
        if args.command == "attest-rehearsal":
            repo = os.environ["GITHUB_REPOSITORY"]
            request = api(repo, f"pulls/{args.pr}")
            base, head = request["base"]["sha"], request["head"]["sha"]
            scope, cases = select(args.candidate, base, head, include_migration=True)
            if scope != "migration":
                raise ValueError("The Git diff must be scoped to a migration rehearsal.")
            packet = json.loads(os.environ["REHEARSAL_PACKET"])
            verify_rehearsal(packet, request, api(repo, f"actions/runs/{args.ci_run}"), cases, repo)
            evidence = packet | {"workflowSha": os.environ["GITHUB_WORKFLOW_SHA"], "ciRunId": args.ci_run}
            args.output.write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")
            return 0
        if args.command == "publish-rehearsal":
            publish_rehearsal(os.environ["GITHUB_REPOSITORY"], args.run_id)
            return 0
    except (ValueError, TypeError, KeyError, OSError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Azure preview readiness: {error}\n")
    if args.command == "select":
        scope, manifest = select(args.repo, args.base, args.head)
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
            print(f"scope={scope}", file=output)
            print(f"cases={json.dumps(manifest, separators=(',', ':'))}", file=output)
        return 0

    cases = validate_cases(json.loads(os.environ["PREVIEW_CASES"]))
    request = make_request(os.environ["SLOT_ENDPOINT"], os.environ["PROBE_API_KEY"])
    run_id = os.environ["GITHUB_RUN_ID"] + "-" + os.environ["GITHUB_RUN_ATTEMPT"]
    results = [run_case(case, request, f"Hosted acceptance {run_id}-{index}") for index, case in enumerate(cases, 1)]
    args.output.write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    return int(any(not step["passed"] for case in results for step in case["steps"]))


if __name__ == "__main__":
    raise SystemExit(main())
