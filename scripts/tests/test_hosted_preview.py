import runpy
import unittest
from pathlib import Path
from unittest.mock import patch


MODULE = runpy.run_path(str(Path(__file__).resolve().parents[1] / "hosted-preview.py"))


class HostedPreviewTests(unittest.TestCase):
    def test_sandbox_report_requires_all_checks_on_the_exact_draft_and_attempt(self):
        require = MODULE["check_sandbox_report"]
        report = {"canaryDraft": "35", "expectedCommit": "head", "canaryBaseSha": "base",
                  "ciRunId": "100", "ciTriggerAttempt": "1", "ciArtifactAttempt": "1",
                  "ciArtifactId": "101", "packageSha256": "a" * 64,
                  **dict.fromkeys(MODULE["SANDBOX_CHECKS"], "success")}
        require(report, 35, "head", "base", 100)
        for field in report:
            with self.subTest(field=field), self.assertRaises((ValueError, KeyError)):
                require(report | {field: "different"}, 35, "head", "base", 100)

    def test_sandbox_readiness_requires_a_current_main_dispatch_and_traceable_evidence(self):
        review = MODULE["review_evidence"]
        run = {"head_sha": "base", "event": "workflow_dispatch", "html_url": "https://example.test/run"}
        request = {"head": {"sha": "candidate"}, "base": {"sha": "base"}}
        evidence = {"pr": "35", "commit": "candidate", "base": "base", "scope": "sandbox",
                    "workflowSha": "base", "canaryRun": 100, "cleanupRun": 101, "operator": 5,
                    "packageSha256": "a" * 64}
        self.assertIn("Azure sandbox rehearsal passed", review(evidence, 35, request, run))
        with self.assertRaises(ValueError):
            review(evidence, 35, request, run | {"event": "workflow_run"})
        with self.assertRaises(ValueError):
            review(evidence, 35, request | {"base": {"sha": "new-base"}}, run)
        with self.assertRaises(ValueError):
            review(evidence | {"cleanupRun": 0}, 35, request, run)

    def test_sandbox_retention_requires_the_publisher_job_and_matching_pr_artifact(self):
        review = MODULE["review"]
        repo = "owner/products"
        run = {"path": MODULE["PREVIEW_WORKFLOW"], "head_branch": "main", "head_sha": "base",
               "head_repository": {"full_name": repo}, "event": "workflow_dispatch", "run_attempt": 1,
               "conclusion": "success", "html_url": f"https://github.com/{repo}/actions/runs/50"}
        evidence = {"pr": "35", "commit": "candidate", "base": "base", "scope": "sandbox",
                    "workflowSha": "base", "canaryRun": 100, "cleanupRun": 101, "operator": 5,
                    "packageSha256": "a" * 64}
        responses = {
            "pulls/35": {"state": "open", "head": {"sha": "candidate"}, "base": {"sha": "base", "ref": "main"}},
            "commits/candidate/status": {"statuses": [{"context": MODULE["READINESS"], "state": "success",
                                                       "target_url": run["html_url"]}]},
            "actions/runs/50": run,
            "actions/runs/50/attempts/1/jobs?per_page=100": {"jobs": []},
        }
        with patch.dict("os.environ", {"GITHUB_REPOSITORY": repo}), patch.dict(review.__globals__, {
            "api": lambda _, path: responses[path],
            "run_evidence": lambda *_: evidence,
        }):
            with self.assertRaisesRegex(ValueError, "sandbox-readiness"):
                review(35, sandbox_only=True)
            responses["actions/runs/50/attempts/1/jobs?per_page=100"]["jobs"] = [{
                "name": "sandbox-readiness", "conclusion": "success",
                "steps": [{"name": "Record Azure sandbox readiness on the tested commit", "conclusion": "success"}],
            }]
            self.assertIn("Azure sandbox rehearsal passed", review(35, sandbox_only=True))
            evidence["pr"] = "36"
            with self.assertRaisesRegex(ValueError, "stale or belongs to a different PR"):
                review(35, sandbox_only=True)

    def test_hosted_readiness_requires_storage_disposal_and_exact_evidence(self):
        run = {"head_sha": "workflow", "html_url": "https://example.test/run"}
        request = {"head": {"sha": "candidate"}, "base": {"sha": "base"}}
        evidence = {"pr": "10", "commit": "candidate", "base": "base", "scope": "migration",
                    "workflowSha": "workflow", "packageSha256": "a" * 64, "stackPlanSha256": "b" * 64,
                    "candidateSqlSha256": "c" * 64, "baselineSqlSha256": "d" * 64,
                    **dict.fromkeys(("deployment", "acceptance", "storage", "disposal"), "success")}
        review = MODULE["review_evidence"]
        self.assertIn("Azure verification passed", review(evidence, 10, request, run))
        self.assertIn("Azure verification passed", review(evidence | {"scope": "feature"}, 10, request, run))
        with self.assertRaises(ValueError):
            review(evidence | {"scope": "feature", "storage": "skipped"}, 10, request, run)
        for field in ("deployment", "acceptance", "storage", "disposal", "base", "commit",
                      "packageSha256", "stackPlanSha256", "candidateSqlSha256", "baselineSqlSha256"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                review(evidence | {field: "stale or failed"}, 10, request, run)

    def test_feature_migration_and_infrastructure_findings_are_distinct(self):
        classify = MODULE["deployment_scope"]
        self.assertEqual("feature", classify(["Products.Api/Products/Delete/DeleteEndpoint.cs"]))
        self.assertEqual("migration", classify(["Products.Api/Shared/Persistence/Migrations/New.cs"]))
        self.assertEqual("migration", classify(["Products.Api/Shared/Persistence/Migrations/New.cs", ".gitattributes"]))
        self.assertEqual("unclassified", classify(["Products.Api/Shared/Persistence/Migrations/New.cs", "unowned-config.json"]))
        self.assertEqual("infrastructure", classify(["infra/main.bicep", "Products.Api/Program.cs"]))
        self.assertEqual("infrastructure", classify(["infra/workbook-queries.json"]))
        self.assertEqual("infrastructure", classify([".github/workflows/ci.yml", "Products.Api/Program.cs"]))
        self.assertEqual("infrastructure", classify(["scripts/hosted-preview.py", "Products.Api/Program.cs"]))
        self.assertEqual("feature", classify(["Directory.Build.props"]))
        self.assertEqual("unclassified", classify(["unowned-config.json"]))
        self.assertEqual("unclassified", classify(["Products.Api/Program.cs", "unowned-config.json"]))
        self.assertEqual("documentation", classify(["README.md"]))

    def test_preview_requires_cases_for_each_changed_feature(self):
        select = MODULE["acceptance_paths"]
        feature = "engineering/PROD-05-delete-product"
        with self.assertRaisesRegex(ValueError, "acceptance.json"):
            select([f"{feature}/requirements.md", "Products.Api/Products/Delete/DeleteEndpoint.cs"])
        self.assertEqual([f"{feature}/acceptance.json"],
                         select([f"{feature}/verification.md", f"{feature}/acceptance.json"]))

    def test_migration_requires_cases_for_changed_requirements_not_inherited_verification_links(self):
        select = MODULE["acceptance_paths"]
        feature = "engineering/PROD-05-delete-product"
        inherited = "engineering/PROD-04-reliable-product-update-event-publication"
        paths = [f"{feature}/requirements.md", f"{feature}/acceptance.json", f"{inherited}/verification.md"]
        self.assertEqual([f"{feature}/acceptance.json"], select(paths, migration=True))
        with self.assertRaisesRegex(ValueError, "acceptance.json"):
            select([*paths, f"{inherited}/requirements.md"], migration=True)

    def test_rejects_unscoped_requests_and_unbounded_expectations(self):
        validate = MODULE["validate_cases"]
        case = {"id": "PROD-05-A01", "requirement": "PROD-05-DELETE", "steps": [
            {"action": "create", "status": 201},
            {"action": "read", "status": 200},
            {"action": "delete", "status": 204, "precondition": "current"},
            {"action": "read", "status": 404},
        ]}
        self.assertEqual([case], validate([case]))
        for invalid in (
            {"action": "read", "status": 200, "url": "https://example.test/"},
            {"action": "delete", "status": 204, "id": 123},
            {"action": "read", "status": [200, 201]},
        ):
            with self.subTest(step=invalid), self.assertRaises(ValueError):
                validate([case | {"steps": [*case["steps"][:2], invalid]}])
        with self.assertRaisesRegex(ValueError, "Read back"):
            validate([case | {"steps": [case["steps"][0], case["steps"][2]]}])

    def test_review_rejects_stale_failed_and_unclassified_evidence(self):
        check = MODULE["review_evidence"]
        run = {"head_sha": "workflow", "html_url": "https://example.test/run"}
        request = {"head": {"sha": "candidate"}, "base": {"sha": "base"}}
        evidence = {"pr": "10", "commit": "candidate", "base": "base", "scope": "feature",
                    "workflowSha": "workflow", "packageSha256": "a" * 64, "deployment": "success",
                    "acceptance": "success", "storage": "success", "disposal": "success",
                    "stackPlanSha256": "b" * 64, "candidateSqlSha256": "c" * 64, "baselineSqlSha256": "d" * 64}
        self.assertIn("Hosted evidence", check(evidence, 10, request, run))
        for invalid in (
            {"commit": "superseded"}, {"base": "superseded"}, {"workflowSha": "different"},
            {"deployment": "failure"}, {"acceptance": "skipped"}, {"scope": "unclassified"},
        ):
            with self.subTest(evidence=invalid), self.assertRaises(ValueError):
                check(evidence | invalid, 10, request, run)
