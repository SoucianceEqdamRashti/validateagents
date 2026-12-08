"""Select and run declarative product acceptance cases with the trusted preview runner."""

import argparse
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


def deployment_scope(paths):
    paths = [PurePosixPath(path) for path in paths]
    if any(path.suffix in {".bicep", ".bicepparam"}
           or path.parts[0] in {"infra", "azure-stack-tool"} and path.suffix not in {".md", ".html"}
           or path.parts[:2] == (".github", "workflows")
           or path.as_posix() in {"scripts/hosted-preview.py", "scripts/test-solution.py"}
           for path in paths):
        return "infrastructure"
    if any(path.parts[:1] == ("Products.Api",) and "Migrations" in path.parts for path in paths):
        return "migration"
    build_files = {"global.json", "Directory.Build.props", "Directory.Build.targets",
                   "Directory.Packages.props", "Products.slnx", "NuGet.config"}
    runtime = False
    for path in paths:
        if path.name in build_files or (path.parts[0] == "Products.Api" and path.suffix not in {".md", ".http"}):
            runtime = True
        elif (path.suffix not in {".md", ".html", ".http", ".c4"}
              and path.parts[0] not in {"Products.Api.Tests", "Products.Architecture.Tests", "engineering"}):
            return "unclassified"
    return "feature" if runtime else "documentation"


def acceptance_paths(paths):
    features = {
        PurePosixPath(path).parent for path in paths
        if re.fullmatch(r"engineering/[^/]+/(requirements\.md|verification\.md|acceptance\.json)", path)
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


def select(repo, base, head):
    result = subprocess.check_output(
        ["git", "-C", str(repo), "diff", "--name-only", "-z", "--no-renames", base + "..." + head], text=True)
    paths = [path for path in result.split("\0") if path]
    scope = deployment_scope(paths)
    manifest = []
    if scope == "feature":
        for path in acceptance_paths(paths):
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


def review(number):
    def gh(*args):
        return subprocess.check_output(["gh", *args], text=True, encoding="utf-8").strip()

    repo = gh("repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner")
    request = json.loads(gh("api", f"repos/{repo}/pulls/{number}"))
    if request["state"] != "open" or request["base"]["ref"] != "main":
        raise ValueError("Hosted review applies to an open PR targeting main.")
    sha = request["head"]["sha"]
    combined = json.loads(gh("api", f"repos/{repo}/commits/{sha}/status"))
    status = next((item for item in combined["statuses"] if item["context"] == "products/azure-preview"), None)
    if not status or status["state"] != "success":
        raise ValueError("The current commit has no successful Azure readiness status.")
    match = re.fullmatch(rf"https://github\.com/{re.escape(repo)}/actions/runs/([0-9]+)", status["target_url"] or "")
    if not match:
        raise ValueError("The readiness status does not reference a run in this repository.")
    run_id = match.group(1)
    run = json.loads(gh("api", f"repos/{repo}/actions/runs/{run_id}"))
    if (run["path"] != ".github/workflows/branch-preview.yml" or run["head_branch"] != "main"
            or run["event"] != "workflow_run" or run["conclusion"] != "success"):
        raise ValueError("The linked run must be the successful trusted preview workflow from main.")
    with tempfile.TemporaryDirectory(prefix="products-azure-evidence-") as directory:
        gh("run", "download", run_id, "--repo", repo, "--name", "products-preview-checks", "--dir", directory)
        evidence = json.loads((Path(directory) / "preview-evidence.json").read_text(encoding="utf-8-sig"))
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
    args = parser.parse_args()
    if args.command == "review":
        try:
            print(review(args.pr))
        except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
            parser.exit(1, f"Azure preview readiness: {error}\n")
        return 0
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
