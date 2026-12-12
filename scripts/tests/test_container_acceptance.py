import runpy
import unittest
from pathlib import Path
from unittest.mock import patch


MODULE = runpy.run_path(str(Path(__file__).resolve().parents[1] / "container-acceptance.py"))


class ContainerAcceptanceTests(unittest.TestCase):
    def test_container_selector_keeps_smoke_and_includes_changed_feature_manifests(self):
        select = MODULE["container_cases"]
        namespace = select.__globals__
        changed = [
            "engineering/PROD-05-product-delete/acceptance.json",
            "engineering/PROD-08-product-approval-workflow/requirements.md",
            "engineering/PREVIEW-01-standing-preview/acceptance.json",
            "engineering/tools/private/acceptance.json",
        ]
        with patch.dict(namespace, {"changed_paths": lambda *args: changed}), \
                patch.dict(namespace, {"read_cases": lambda repo, head, paths: paths}):
            self.assertEqual([
                "engineering/PREVIEW-01-standing-preview/acceptance.json",
                "engineering/PROD-05-product-delete/acceptance.json",
                "engineering/PROD-08-product-approval-workflow/acceptance.json",
            ], select(Path("."), "base", "head"))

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


    def test_approval_smoke_requires_the_complete_bounded_sequence(self):
        validate = MODULE["validate_cases"]
        steps = MODULE["APPROVAL_STEPS"]
        case = {"id": "PROD-08-SMOKE", "requirement": "PROD-08-VISIBILITY", "kind": "approval", "steps": steps}
        self.assertEqual([case], validate([case]))
        for invalid in (steps[:2] + steps[3:], [*steps[:2], steps[2] | {"anonymous": True}, steps[3]]):
            with self.subTest(steps=invalid), self.assertRaisesRegex(ValueError, "Approval smoke"):
                validate([case | {"steps": invalid}])
