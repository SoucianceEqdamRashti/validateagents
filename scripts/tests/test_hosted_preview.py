import runpy
import unittest
from pathlib import Path


MODULE = runpy.run_path(str(Path(__file__).resolve().parents[1] / "hosted-preview.py"))


class HostedPreviewTests(unittest.TestCase):
    def test_feature_migration_and_infrastructure_findings_are_distinct(self):
        classify = MODULE["deployment_scope"]
        self.assertEqual("feature", classify(["Products.Api/Products/Delete/DeleteEndpoint.cs"]))
        self.assertEqual("migration", classify(["Products.Api/Shared/Persistence/Migrations/New.cs"]))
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

    def test_delete_uses_only_the_fixture_and_distinguishes_stale_and_current_tags(self):
        records = []
        results = iter([
            (201, {"id": 42}, {}),
            (200, {"id": 42, "name": "preview-1", "price": 1}, {"etag": '"version-1"'}),
            (204, None, {}),
            (200, {"id": 42, "name": "preview-1", "price": 2}, {"etag": '"version-2"'}),
            (412, None, {}),
            (204, None, {}),
            (404, None, {}),
        ])

        def request(*request):
            records.append(request)
            return next(results)

        case = {"id": "PROD-05-A01", "requirement": "PROD-05-DELETE", "steps": [
            {"action": "create", "status": 201}, {"action": "read", "status": 200},
            {"action": "update", "status": 204, "precondition": "current"},
            {"action": "read", "status": 200},
            {"action": "delete", "status": 412, "precondition": "stale"},
            {"action": "delete", "status": 204, "precondition": "current"},
            {"action": "read", "status": 404},
        ]}
        result = MODULE["run_case"](case, request, "preview-1")
        self.assertTrue(all(step["passed"] for step in result["steps"]))
        self.assertEqual(("DELETE", "/api/products/42", True, '"version-1"', None), records[4])
        self.assertEqual(("DELETE", "/api/products/42", True, '"version-2"', None), records[5])

    def test_a_wrong_fixture_never_reaches_a_mutation(self):
        requests = []

        def request(method, *args):
            requests.append(method)
            if method == "POST":
                return 201, {"id": 42}, {}
            return 200, {"id": 42, "name": "another run", "price": 1}, {}

        case = {"id": "PROD-05-A01", "requirement": "PROD-05-DELETE", "steps": [
            {"action": "create", "status": 201}, {"action": "read", "status": 200},
            {"action": "delete", "status": 204},
        ]}
        result = MODULE["run_case"](case, request, "my run")
        self.assertEqual(["POST", "GET"], requests)
        self.assertEqual("Fixture contents differ", result["steps"][1]["observed"])
        self.assertEqual("Skipped", result["steps"][2]["observed"])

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
