import runpy
import unittest
from pathlib import Path
from unittest.mock import patch


MODULE = runpy.run_path(str(Path(__file__).resolve().parents[1] / "hosted-preview.py"))


class HostedPreviewTests(unittest.TestCase):
    def test_container_selector_keeps_smoke_and_includes_changed_feature_manifests(self):
        select = MODULE["container_cases"]
        namespace = select.__globals__
        changed = [
            "engineering/PROD-08-product-approval-workflow/acceptance.json",
            "engineering/PROD-08-product-approval-workflow/requirements.md",
            "engineering/PREVIEW-01-standing-preview/acceptance.json",
            "engineering/tools/private/acceptance.json",
        ]
        with patch.dict(namespace, {"changed_paths": lambda *args: changed}), \
                patch.dict(namespace, {"read_cases": lambda repo, head, paths: paths}):
            self.assertEqual([
                "engineering/PREVIEW-01-standing-preview/acceptance.json",
                "engineering/PROD-08-product-approval-workflow/acceptance.json",
            ], select(Path("."), "base", "head"))

    def test_explicit_rebaseline_admits_only_an_unchanged_schema_feature(self):
        scope = MODULE["rebaseline_scope"]
        self.assertEqual("migration", scope("feature"))
        for rejected in ("migration", "documentation", "unclassified"):
            with self.assertRaises(ValueError):
                scope(rejected)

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
            with self.assertRaisesRegex(ValueError, "application preview or delivery publisher"):
                review(35)
            responses["commits/candidate/status"]["statuses"].insert(0, {
                "context": MODULE["DELIVERY_READINESS"], "state": "pending", "target_url": run["html_url"],
            })
            with self.assertRaisesRegex(ValueError, "no successful Azure readiness status"):
                review(35, sandbox_only=True)
            responses["commits/candidate/status"]["statuses"][0]["state"] = "success"
            evidence["pr"] = "36"
            with self.assertRaisesRegex(ValueError, "stale or belongs to a different PR"):
                review(35, sandbox_only=True)

    def test_delivery_advisory_is_independent_of_application_scope(self):
        check = MODULE["check_delivery_advisory"]
        evidence = {"pr": "35", "commit": "head", "base": "base", "workflowSha": "base",
                    "scope": "migration", "deliveryRequired": True}
        check(evidence, 35, "head", "base")
        check({key: value for key, value in (evidence | {"scope": "infrastructure"}).items()
               if key != "deliveryRequired"}, 35, "head", "base")
        for invalid in ({"deliveryRequired": False}, {"deliveryRequired": "true"}, {"base": "stale"},
                        {"commit": "stale"}, {"workflowSha": "stale"}, {"pr": "36"}):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                check(evidence | invalid, 35, "head", "base")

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
        self.assertIn("Azure verification passed", review(
            evidence | {"deliveryRequired": True, "schema": "success"}, 10, request, run))
        with self.assertRaises(ValueError):
            review(evidence | {"deliveryRequired": True, "schema": "skipped"}, 10, request, run)
        with self.assertRaises(ValueError):
            review(evidence | {"scope": "feature", "storage": "skipped"}, 10, request, run)
        for field in ("deployment", "acceptance", "storage", "disposal", "base", "commit",
                      "packageSha256", "stackPlanSha256", "candidateSqlSha256", "baselineSqlSha256"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                review(evidence | {field: "stale or failed"}, 10, request, run)

    def test_feature_migration_and_infrastructure_findings_are_distinct(self):
        classify = MODULE["deployment_scope"]
        for paths, expected in (
            (["Products.Api/Products/Delete/DeleteEndpoint.cs"], ("feature", False)),
            (["Products.Api/Shared/Persistence/Migrations/New.cs"], ("migration", False)),
            (["Products.Api/Shared/Persistence/Migrations/New.cs", ".gitattributes"], ("migration", False)),
            (["Products.Api/Shared/Persistence/Migrations/New.cs", "unowned-config.json"], ("unclassified", False)),
            (["infra/main.bicep", "Products.Api/Program.cs"], ("feature", True)),
            (["infra/workbook-queries.json"], ("documentation", True)),
            ([".github/workflows/ci.yml", "Products.Api/Program.cs"], ("feature", True)),
            ([".github/workflows/ci.yml", "Products.Api/Shared/Persistence/Migrations/New.cs"], ("migration", True)),
            ([".github/workflows/ci.yml", "Products.Api/Program.cs", "unowned-config.json"], ("unclassified", True)),
            (["scripts/hosted-preview.py", "Products.Api/Program.cs"], ("feature", True)),
            (["scripts/Invoke-HostedAcceptance.ps1"], ("documentation", True)),
            (["Products.Api.Tests/ProductTests.cs", "engineering/verification/stryker.json",
              "infra/tests/Deployment.Tests.ps1", "scripts/tests/test_hosted_preview.py"], ("documentation", False)),
            (["Directory.Build.props"], ("feature", False)),
            (["unowned-config.json"], ("unclassified", False)),
            (["Products.Api/Program.cs", "unowned-config.json"], ("unclassified", False)),
            (["README.md"], ("documentation", False)),
        ):
            with self.subTest(paths=paths):
                self.assertEqual(expected, classify(paths))

    def test_standing_feature_evidence_requires_same_schema_without_migration_helper_outcomes(self):
        review = MODULE["review_evidence"]
        run = {"head_sha": "workflow", "html_url": "https://example.test/run"}
        request = {"head": {"sha": "candidate"}, "base": {"sha": "base"}}
        evidence = {"pr": "10", "commit": "candidate", "base": "base", "scope": "feature",
                    "workflowSha": "workflow", "packageSha256": "a" * 64, "deliveryRequired": True,
                    "deployment": "success", "acceptance": "success", "schema": "success",
                    "storage": "skipped", "disposal": "skipped"}
        self.assertIn("Azure verification passed", review(evidence, 10, request, run))
        for invalid in ({"schema": "skipped"}, {"deliveryRequired": "false"}, {"packageSha256": "invalid"},
                        {"acceptance": "failure"}, {"storage": "success"}, {"disposal": "failure"},
                        {"scope": "migration"}):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                review(evidence | invalid, 10, request, run)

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
