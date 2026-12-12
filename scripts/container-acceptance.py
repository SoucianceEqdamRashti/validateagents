"""Select bounded acceptance cases from the exact Docker verification candidate."""

import argparse
import json
import re
import subprocess
from pathlib import Path, PurePosixPath


IDENTIFIER = re.compile(r"[A-Z][A-Z0-9-]{2,63}")
METHODS = {"create": "POST", "read": "GET", "update": "PUT", "delete": "DELETE"}
APPROVAL_STEPS = [
    {"action": "create", "status": 202},
    {"action": "read", "status": 404},
    {"action": "approve", "status": 200},
    {"action": "read", "status": 200},
]
MAX_CASES = 12


def validate_cases(cases):
    if not isinstance(cases, list) or not 1 <= len(cases) <= MAX_CASES:
        raise ValueError(f"Provide 1 to {MAX_CASES} container acceptance cases.")
    ids = set()
    for case in cases:
        if not isinstance(case, dict) or set(case) not in ({"id", "requirement", "steps"},
                                                           {"id", "requirement", "steps", "kind"}):
            raise ValueError("A case must contain id, requirement and steps.")
        if any(not isinstance(case[key], str) or not IDENTIFIER.fullmatch(case[key])
               for key in ("id", "requirement")) or case["id"] in ids:
            raise ValueError("Case and requirement IDs must be portable and case IDs must be unique.")
        ids.add(case["id"])
        steps = case["steps"]
        if "kind" in case:
            if case["kind"] != "approval" or steps != APPROVAL_STEPS:
                raise ValueError("Approval smoke must create, check invisibility, approve and read the product.")
            continue
        if not isinstance(steps, list) or not 2 <= len(steps) <= 12:
            raise ValueError("Each case requires fixture creation and at least one assertion, up to 12 steps.")
        for index, step in enumerate(steps):
            if not isinstance(step, dict) or set(step) - {"action", "status", "anonymous", "precondition"}:
                raise ValueError("Unsupported container request field.")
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
            raise ValueError("Container acceptance manifest exceeds the size limit.")
        requirements = subprocess.check_output(
            ["git", "-C", str(repo), "show", f"{head}:{PurePosixPath(path).parent}/requirements.md"], text=True)
        for case in validate_cases(json.loads(raw)):
            if not re.search(r"^##\s+" + re.escape(case["requirement"]) + r"(?:\s|$)", requirements, re.MULTILINE):
                raise ValueError(f"Unknown requirement {case['requirement']} in {path}.")
            manifest.append(case)
    return validate_cases(manifest)


def container_cases(repo, base, head):
    smoke = "engineering/PREVIEW-01-standing-preview/acceptance.json"
    approval = "engineering/PROD-08-product-approval-workflow/acceptance.json"
    manifests = {smoke, approval}
    manifests.update(path for path in changed_paths(repo, base, head, "AM")
                     if re.fullmatch(r"engineering/[^/]+/acceptance\.json", path))
    return read_cases(repo, head, sorted(manifests))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("repo", type=Path)
    parser.add_argument("base")
    parser.add_argument("head")
    args = parser.parse_args()
    try:
        cases = container_cases(args.repo, args.base, args.head)
        print(json.dumps(cases, separators=(",", ":")))
    except (ValueError, KeyError, OSError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Container acceptance: {error}\n")


if __name__ == "__main__":
    main()
