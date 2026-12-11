import copy
import json
from pathlib import Path
import runpy
import tempfile
import unittest


ENGINEERING = Path(__file__).resolve().parents[2] / "engineering"
FEATURE = ENGINEERING / "PROD-07-bulk-product-update"
MODULE = runpy.run_path(str(ENGINEERING / "verification" / "stryker-shards.py"))
CONFIG = FEATURE / "stryker.json"
FILES = {
    "bulk": "Products/BulkUpdate/BulkUpdateProductEndpoint.cs",
    "approval": "Products/Approval/ProductApprovalEndpoints.cs",
    "persistence": "Shared/Persistence/ProductsDbContext.cs",
    "endpoints": "Products/Add/AddProductEndpoint.cs",
}


def mutant(line, status):
    return {
        "id": str(line),
        "status": status,
        "mutatorName": "Boolean mutation",
        "replacement": "false",
        "location": {
            "start": {"line": line, "column": 1},
            "end": {"line": line, "column": 4},
        },
    }


class StrykerShardsTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.summary = self.root / "summary.md"
        self.config = MODULE["load_config"](CONFIG)

    def report(self, shard, files, project_root="/runner/Products.Api", tests=("RepresentativeTest",)):
        directory = self.root / f"prod07-mutation-{shard}"
        directory.mkdir(exist_ok=True)
        path = directory / "mutation-report.json"
        path.write_text(json.dumps({
            "schemaVersion": "2",
            "projectRoot": project_root,
            "files": {f"{project_root}/{name}": {"mutants": variants} for name, variants in files.items()},
            "testFiles": {"Products.Api.Tests/Test.cs": {"tests": [{"name": name} for name in tests]}},
        }), encoding="utf-8")
        return path

    def shards(self, bulk=(), approval=(), persistence=(), endpoints=()):
        variants = dict(bulk=bulk, approval=approval, persistence=persistence, endpoints=endpoints)
        for shard, statuses in variants.items():
            self.report(shard, {FILES[shard]: [
                mutant(index, status) for index, status in enumerate(statuses, 1)
            ]})

    def merge(self, baseline=None):
        return MODULE["merge"](self.config, self.root, self.summary, baseline)

    def test_shard_configs_partition_master_and_inherit_selection_and_other_settings(self):
        original = self.config["stryker-config"]
        patterns = []
        for shard in FILES:
            path = self.root / f"{shard}.json"
            MODULE["write_config"](self.config, shard, path)
            generated = json.loads(path.read_text(encoding="utf-8"))["stryker-config"]
            patterns.extend(generated["mutate"])
            self.assertEqual(original | {
                "mutate": generated["mutate"],
                "thresholds": original["thresholds"] | {"break": 0},
            }, generated)
        self.assertCountEqual(original["mutate"], patterns)

    def test_master_pattern_without_a_shard_is_rejected(self):
        invalid = copy.deepcopy(self.config)
        invalid["stryker-config"]["mutate"].append("**/Other/*.cs")
        path = self.root / "invalid.json"
        path.write_text(json.dumps(invalid), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "partition"):
            MODULE["load_config"](path)

    def test_gate_weights_each_mutant_and_counts_timeout_as_detected(self):
        self.shards(bulk=["Killed"] * 18 + ["Timeout"], approval=["Survived"])
        self.assertEqual(0, self.merge())
        self.assertIn("Combined score 95.00% (19/20)", self.summary.read_text(encoding="utf-8"))

    def test_gate_counts_no_coverage_and_does_not_round_to_pass(self):
        self.shards(bulk=["Killed"] * 9499, approval=["NoCoverage"] * 501)
        self.assertEqual(1, self.merge())
        self.assertIn("Mutation gate failed", self.summary.read_text(encoding="utf-8"))

    def test_gate_requires_native_reports_from_every_shard_and_some_scoreable_evidence(self):
        self.shards()
        with self.assertRaisesRegex(ValueError, "No shard"):
            self.merge()
        (self.root / "prod07-mutation-endpoints" / "mutation-report.json").unlink()
        with self.assertRaises(FileNotFoundError):
            self.merge()

    def test_wrong_owner_and_unfinished_status_fail_even_with_other_passing_results(self):
        self.shards(bulk=["Killed"])
        self.report("approval", {FILES["bulk"]: [mutant(1, "Killed")]})
        with self.assertRaisesRegex(ValueError, "outside its scope"):
            self.merge()
        self.report("approval", {FILES["approval"]: [mutant(1, "Pending")]})
        with self.assertRaisesRegex(ValueError, "incomplete"):
            self.merge()

    def test_unrelated_ignored_and_compile_error_rows_do_not_enter_the_score(self):
        self.shards(bulk=["Killed"])
        self.report("approval", {
            FILES["bulk"]: [mutant(1, "Ignored")],
            FILES["approval"]: [mutant(2, "CompileError")],
        })
        self.assertEqual(0, self.merge())
        self.assertIn("Combined score 100.00% (1/1)", self.summary.read_text(encoding="utf-8"))

    def test_duplicate_identity_is_rejected_even_when_native_ids_differ(self):
        self.shards()
        self.report("bulk", {FILES["bulk"]: [mutant(1, "Killed"), mutant(1, "Killed") | {"id": "99"}]})
        with self.assertRaisesRegex(ValueError, "repeats a scoreable mutant"):
            self.merge()

    def test_gate_requires_same_test_population_including_theory_name_counts(self):
        self.shards(bulk=["Killed"])
        self.report("approval", {FILES["approval"]: []}, tests=("RepresentativeTest", "RepresentativeTest"))
        with self.assertRaisesRegex(ValueError, "different test population"):
            self.merge()

    def test_optional_baseline_compares_canonical_ids_and_discloses_timeout_changes(self):
        self.shards(bulk=["Killed"], approval=["Timeout"])
        baseline = self.report("unsharded", {
            FILES["bulk"]: [mutant(1, "Timeout") | {"id": "9"}],
            FILES["approval"]: [mutant(1, "Killed") | {"id": "10"}],
        }, "C:/reproduction/Products.Api")
        self.assertEqual(0, self.merge(baseline))
        notes = self.summary.read_text(encoding="utf-8")
        self.assertIn("0 missing, 0 added", notes)
        self.assertIn("New timeouts", notes)
        self.assertIn("Previous timeouts no longer reported", notes)
        self.report("unsharded", {FILES["bulk"]: [mutant(2, "Killed")]})
        self.assertEqual(1, self.merge(baseline))
        self.assertIn("1 missing, 2 added", self.summary.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
