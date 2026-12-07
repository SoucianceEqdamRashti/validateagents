import runpy
from pathlib import Path
import unittest


check = runpy.run_path(str(Path(__file__).resolve().parents[1] / "check-avm-first.py"))
HEADER = "ProviderNamespace,ResourceType,ModuleName,ModuleStatus\n"
STORAGE = "Microsoft.Storage,storageAccounts,avm/res/storage/storage-account,Available\n"
WORKBOOK = "Microsoft.Insights,workbooks,avm/res/insights/workbook,Proposed\n"


def resource(resource_type, *, existing=False):
    return {"type": resource_type, "isExisting": existing, "range": {"start": {"line": 7}}}


def module(path):
    return {"type": "<module>", "relativePath": path}


class AvmFirstTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(__file__).resolve().parents[2]
        self.modules = check["published_modules"](HEADER + STORAGE + WORKBOOK)
        self.entrypoints = {"infra/main.bicep"}

    def violations(self, graphs):
        local = check["local_modules"](self.root, graphs, self.entrypoints)
        return list(check["findings"](self.root, graphs, local, self.modules))

    def test_unreferenced_local_module_is_rejected_when_avm_exists(self):
        violations = self.violations({
            "infra/main.bicep": [],
            "infra/experimental/storage.bicep": [resource("microsoft.storage/StorageAccounts")],
        })
        self.assertEqual(len(violations), 1)
        self.assertIn("infra/experimental/storage.bicep:8: AVM-001", violations[0])
        self.assertIn("br/public:avm/res/storage/storage-account:<version>", violations[0])

    def test_registered_entrypoint_is_also_checked_when_used_as_a_local_module(self):
        violations = self.violations({
            "infra/main.bicep": [resource("Microsoft.Storage/storageAccounts")],
            "infra/wrapper.bicep": [module("./main.bicep")],
        })
        self.assertEqual(len(violations), 1)
        self.assertTrue(violations[0].startswith("infra/main.bicep:8"))

    def test_avm_wrapper_existing_resource_and_unpublished_candidate_are_allowed(self):
        self.assertFalse(self.violations({
            "infra/main.bicep": [resource("Microsoft.Storage/storageAccounts")],
            "infra/wrapper.bicep": [
                module("br/public:avm/res/storage/storage-account:0.21.1"),
                resource("Microsoft.Storage/storageAccounts", existing=True),
                resource("Microsoft.Insights/workbooks"),
            ],
        }))

    def test_catalog_accepts_published_orphaned_modules_but_not_deprecated_modules(self):
        modules = check["published_modules"](HEADER + STORAGE.replace("Available", "Orphaned") +
            WORKBOOK.replace("Proposed", "Deprecated"))
        self.assertIn("microsoft.storage/storageaccounts", modules)
        self.assertNotIn("microsoft.insights/workbooks", modules)

    def test_empty_or_invalid_catalog_cannot_pass(self):
        for contents in ("<html>Unavailable</html>", HEADER + WORKBOOK, HEADER + STORAGE.replace("Available", "Other")):
            with self.subTest(contents=contents), self.assertRaises(ValueError):
                check["published_modules"](contents)

    def test_arm_child_resources_use_their_qualified_resource_type(self):
        resources = [{"type": "Microsoft.Storage/storageAccounts", "resources": [
            {"type": "blobServices", "resources": [{"type": "containers"}]},
        ]}]
        self.assertEqual(list(check["arm_resources"](resources)), [
            "Microsoft.Storage/storageAccounts",
            "Microsoft.Storage/storageAccounts/blobServices",
            "Microsoft.Storage/storageAccounts/blobServices/containers",
        ])
