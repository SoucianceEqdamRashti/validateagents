"""Translate an authorized GitHub PR review into candidate-bound CLI evidence."""

import json
import os
import re
import subprocess
import sys
from pathlib import Path
from urllib.parse import quote


RULE_ID = "GOV-003-REVIEW"
APPROVAL = f"{RULE_ID}: approved"


def api(*args):
    return json.loads(subprocess.check_output(["gh", "api", *args], text=True, encoding="utf-8"))


def has_write_access(repo_api, login):
    endpoint = f"{repo_api}/collaborators/{quote(login, safe='')}/permission"
    response = subprocess.run(
        ["gh", "api", "--include", endpoint], capture_output=True, text=True, encoding="utf-8"
    )
    headers, _, body = response.stdout.partition("\n\n")
    if re.match(r"HTTP/\S+ 404(?:\s|$)", headers):
        return False
    response.check_returncode()
    return json.loads(body)["permission"] in {"write", "maintain", "admin"}


def qualifying_review(reviews, author_id, head, has_write_access):
    latest = {}
    for review in reviews:
        user = review.get("user")
        if not user or user["type"] != "User" or user["id"] == author_id:
            continue
        if review["state"] in {"APPROVED", "CHANGES_REQUESTED", "DISMISSED"}:
            latest[user["id"]] = review

    for review in reversed(list(latest.values())):
        if (
            review["state"] == "APPROVED"
            and review["commit_id"] == head
            and APPROVAL in (review["body"] or "").splitlines()
            and has_write_access(review["user"]["login"])
        ):
            return review
    return None


def main(report_path, evidence_path):
    report = json.loads(Path(report_path).read_text(encoding="utf-8"))
    errors = [finding for finding in report["findings"] if finding["severity"] == "error"]
    if report["exitCode"] != 1 or not errors or any(
        (finding["ruleId"], finding["kind"]) != (RULE_ID, "pending-review") for finding in errors
    ):
        return

    event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
    pull_request = event["pull_request"]
    repo_api = f"repos/{os.environ['GITHUB_REPOSITORY']}"
    pr_api = f"{repo_api}/pulls/{pull_request['number']}"
    if api(pr_api)["head"]["sha"] != pull_request["head"]["sha"]:
        return

    pages = api("--paginate", "--slurp", f"{pr_api}/reviews?per_page=100")

    review = qualifying_review(
        (review for page in pages for review in page),
        pull_request["user"]["id"],
        pull_request["head"]["sha"],
        lambda login: has_write_access(repo_api, login),
    )
    if review is None:
        return

    evidence = {key: report[key] for key in ("snapshotFingerprint", "baseFingerprint", "policyFingerprint")}
    evidence["reviews"] = [
        {
            "ruleId": RULE_ID,
            "path": finding["path"],
            "reviewer": review["user"]["login"],
            "evidence": f"{pull_request['html_url']}#pullrequestreview-{review['id']}",
        }
        for finding in errors
    ]
    Path(evidence_path).write_text(json.dumps(evidence), encoding="utf-8")


if __name__ == "__main__":
    main(*sys.argv[1:])
