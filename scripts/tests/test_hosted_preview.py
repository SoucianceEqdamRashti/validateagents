import runpy
import unittest
from pathlib import Path


MODULE = runpy.run_path(str(Path(__file__).resolve().parents[1] / "hosted-preview.py"))


class HostedPreviewTests(unittest.TestCase):
    def test_automatic_migration_readiness_requires_storage_disposal_and_exact_evidence(self):
        run = {"head_sha": "workflow", "html_url": "https://example.test/run"}
        request = {"head": {"sha": "candidate"}, "base": {"sha": "base"}}
        evidence = {"pr": "10", "commit": "candidate", "base": "base", "scope": "migration",
                    "workflowSha": "workflow", "packageSha256": "a" * 64, "stackPlanSha256": "b" * 64,
                    "candidateSqlSha256": "c" * 64, "baselineSqlSha256": "d" * 64,
                    **dict.fromkeys(("deployment", "acceptance", "storage", "disposal"), "success")}
        review = MODULE["review_evidence"]
        self.assertIn("disposal passed", review(evidence, 10, request, run))
        for field in ("deployment", "acceptance", "storage", "disposal", "base", "commit",
                      "packageSha256", "stackPlanSha256", "candidateSqlSha256", "baselineSqlSha256"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                review(evidence | {field: "stale or failed"}, 10, request, run)

    def test_migration_provenance_requires_completed_owner_dispatch_from_main(self):
        run = {"path": ".github/workflows/attest-azure-migration.yml", "event": "workflow_dispatch",
               "head_branch": "main", "conclusion": "success", "status": "completed", "run_attempt": 1,
               "head_repository": {"full_name": "owner/products"}, "actor": {"id": 99}}
        trusted = MODULE["trusted_rehearsal_run"]
        self.assertTrue(trusted(run, "owner/products", 99))
        for change in ({"head_branch": "feature"}, {"path": "other.yml"}, {"status": "in_progress"},
                       {"actor": {"id": 100}}, {"head_repository": {"full_name": "fork/products"}},
                       {"run_attempt": 2}, {"event": "pull_request"}, {"conclusion": "cancelled"}):
            with self.subTest(run=change):
                self.assertFalse(trusted(run | change, "owner/products", 99))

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

    def test_review_rejects_stale_failed_and_migration_evidence(self):
        check = MODULE["review_evidence"]
        run = {"head_sha": "workflow", "html_url": "https://example.test/run"}
        request = {"head": {"sha": "candidate"}, "base": {"sha": "base"}}
        evidence = {"pr": "10", "commit": "candidate", "base": "base", "scope": "feature",
                    "workflowSha": "workflow", "packageSha256": "a" * 64, "deployment": "success",
                    "acceptance": "success"}
        self.assertIn("Hosted evidence", check(evidence, 10, request, run))
        for invalid in (
            {"commit": "superseded"}, {"base": "superseded"}, {"workflowSha": "different"},
            {"deployment": "failure"}, {"acceptance": "skipped"}, {"scope": "migration"},
        ):
            with self.subTest(evidence=invalid), self.assertRaises(ValueError):
                check(evidence | invalid, 10, request, run)
