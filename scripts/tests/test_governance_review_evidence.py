import runpy
import subprocess
import unittest
from pathlib import Path
from unittest.mock import patch


MODULE = runpy.run_path(str(Path(__file__).resolve().parents[1] / "governance-review-evidence.py"))
APPROVAL = "GOV-003-REVIEW: approved"


def review(user_id, login="maintainer", user_type="User", **overrides):
    return {
        "user": {"id": user_id, "login": login, "type": user_type},
        "state": "APPROVED",
        "commit_id": "current",
        "body": APPROVAL,
    } | overrides


class ReviewEligibilityTests(unittest.TestCase):
    def select(self, reviews):
        return MODULE["qualifying_review"](
            reviews, author_id=1, head="current", has_write_access=lambda login: login == "maintainer"
        )

    def test_requires_an_independent_eligible_approval_on_the_current_head(self):
        for invalid in (
            review(1),
            review(2, login="reader"),
            review(2, user_type="Bot"),
            review(2, commit_id="old"),
            review(2, body="General approval"),
        ):
            with self.subTest(review=invalid):
                self.assertIsNone(self.select([invalid]))
        approval = review(2)
        self.assertIs(approval, self.select([approval]))

    def test_latest_decision_replaces_approval_but_comments_preserve_it(self):
        approval = review(2)
        for state in ("CHANGES_REQUESTED", "DISMISSED"):
            with self.subTest(state=state):
                self.assertIsNone(self.select([approval, review(2, state=state)]))
        self.assertIs(approval, self.select([approval, review(2, state="COMMENTED")]))

    def test_removed_access_is_ineligible_and_unavailable_api_fails_the_check(self):
        check = MODULE["has_write_access"]
        missing = subprocess.CompletedProcess([], 1, 'HTTP/2 404 Not Found\n\n{}')
        unavailable = subprocess.CompletedProcess([], 1, 'HTTP/2 503 Service Unavailable\n\n{}')
        allowed = subprocess.CompletedProcess([], 0, 'HTTP/2 200 OK\n\n{"permission":"write"}')
        with patch("subprocess.run", side_effect=[missing, unavailable, allowed]):
            self.assertFalse(check("repos/owner/repo", "former-member"))
            with self.assertRaises(subprocess.CalledProcessError):
                check("repos/owner/repo", "maintainer")
            self.assertTrue(check("repos/owner/repo", "maintainer"))
