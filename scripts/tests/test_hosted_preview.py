import runpy
import unittest
from copy import deepcopy
from pathlib import Path
from unittest.mock import Mock, patch


MODULE = runpy.run_path(str(Path(__file__).resolve().parents[1] / "hosted-preview.py"))


class HostedPreviewTests(unittest.TestCase):
    def test_migration_attestation_checks_revision_ci_and_every_hosted_step(self):
        repository = "owner/products"
        head, base = "a" * 40, "b" * 40
        request = {"number": 12, "state": "open", "draft": True,
                   "head": {"sha": head, "repo": {"full_name": repository}},
                   "base": {"sha": base, "ref": "main"}}
        ci = {"id": 1234, "path": ".github/workflows/ci.yml", "head_sha": head,
              "head_repository": {"full_name": repository}, "event": "pull_request", "conclusion": "success",
              "pull_requests": [{"number": 12, "head": {"sha": head}, "base": {"sha": base}}]}
        steps = [{"action": "create", "status": 201}, {"action": "read", "status": 200},
                 {"action": "delete", "status": 204, "precondition": "current"}]
        cases = [{"id": "PROD-05-AZURE", "requirement": "PROD-05-COMMIT", "steps": steps}]
        result = {"id": cases[0]["id"], "requirement": cases[0]["requirement"], "steps": [
            {"action": step["action"], "expected": step["status"], "observed": step["status"], "passed": True}
            for step in steps
        ]}
        receipt = {"pr": 12, "head": head, "base": base, "approval": "c" * 64,
                   "packageSha256": "d" * 64, "sqlSha256": "e" * 64,
                   "endpoint": "https://app-products-dev-pilot-preview.azurewebsites.net",
                   "database": f"products_pr12_{head[:8]}", "currentDraft": "Verified",
                   **dict.fromkeys(("migrations", "hostedChecks", "storageChecks", "restoration", "cleanup"), "Passed")}
        packet = {"receipt": receipt, "cases": [result], "manifestSha256": MODULE["manifest_digest"](cases)}
        validate = MODULE["verify_rehearsal"]
        validate(packet, request, ci, cases, repository)
        for field in ("migrations", "hostedChecks", "storageChecks", "restoration", "cleanup", "currentDraft"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                validate(packet | {"receipt": receipt | {field: "Pending"}}, request, ci, cases, repository)
        for invalid in ({"base": "f" * 40}, {"head": base}, {"sqlSha256": "bad"},
                        {"database": "products_preview"}, {"database": "products_pr12_0abc1234"},
                        {"endpoint": "https://app-products-dev-pilot.azurewebsites.net"}):
            with self.subTest(receipt=invalid), self.assertRaises(ValueError):
                validate(packet | {"receipt": receipt | invalid}, request, ci, cases, repository)
        for invalid in ({"conclusion": "failure"}, {"event": "push"}, {"path": "different.yml"}, {"pull_requests": []}):
            with self.subTest(ci=invalid), self.assertRaises(ValueError):
                validate(packet, request, ci | invalid, cases, repository)
        with self.assertRaises(ValueError):
            validate(packet, request | {"draft": False}, ci, cases, repository)
        for invalid in ({"action": "update"}, {"observed": 412}, {"passed": 1}):
            changed = deepcopy(packet)
            changed["cases"][0]["steps"][2].update(invalid)
            with self.subTest(step=invalid), self.assertRaises(ValueError):
                validate(changed, request, ci, cases, repository)
        with self.assertRaises(ValueError):
            validate(packet | {"cases": []}, request, ci, cases, repository)
        with self.assertRaises(ValueError):
            validate(packet | {"manifestSha256": "f" * 64}, request, ci, cases, repository)

        publish = MODULE["publish_rehearsal"]
        run_url = f"https://github.com/{repository}/actions/runs/4321"
        lookup = Mock(return_value=request)
        status = Mock()
        with patch.dict(publish.__globals__, {"rehearsal_evidence": Mock(return_value=(receipt, {"html_url": run_url})),
                                             "api": lookup, "gh": status}):
            publish(repository, 4321)
            status.assert_called_once_with("api", "--method", "POST", f"repos/{repository}/statuses/{head}",
                                           "-f", "state=success", "-f", "context=products/azure-preview",
                                           "-f", "description=Verified Azure migration rehearsal", "-f", f"target_url={run_url}")
            status.reset_mock()
            lookup.return_value = request | {"base": {"sha": "f" * 40, "ref": "main"}}
            with self.assertRaises(ValueError):
                publish(repository, 4321)
            status.assert_not_called()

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
