"""Generate AUTH-01 cases and independently measure their finite-domain coverage."""

import argparse
import hashlib
import itertools
import json
import re
from pathlib import Path


ROOT = Path(__file__).resolve().parents[4]
DESIGN = Path(__file__).resolve().parent
DOMAIN = ROOT / "engineering/features/AUTH-01-api-key-authentication/models/auth-01/domain.json"
APPROVED = ROOT / "Products.Api.Tests/Shared/Authentication/Fixtures/AUTH-01.json"
MANIFEST = ROOT / "engineering/features/AUTH-01-api-key-authentication/models/auth-01/manifest.json"
MODEL_REPORT = ROOT / "engineering/verification/model-verification.json"
REQUIREMENTS = ROOT / "engineering/features/AUTH-01-api-key-authentication/requirements.md"


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def feasible(case, constraints):
    for rule in constraints:
        if case[rule["factor"]] != rule["value"]:
            continue
        if any(case[key] != value for key, value in rule.get("equals", {}).items()):
            return False
        if any(case[key] == value for key, value in rule.get("excludes", {}).items()):
            return False
        if any(case[key] not in values for key, values in rule.get("allowed", {}).items()):
            return False
    return True


def select(domain):
    factors = domain["factors"]
    positions = {target: index for index, target in enumerate(factors["target"])}
    slots = [token for token in factors["first"] if token != "none"]
    cases = []
    for allowlist_index, allowlist in enumerate(factors["allowlist"]):
        for endpoint, target in itertools.product(factors["endpoint"], factors["target"]):
            if (endpoint == "create-product") != (target in ("valid", "invalid")):
                continue
            cases.append((endpoint, target, allowlist, "none", 0, "none", "none"))
            for name, first in itertools.product(("canonical", "lowercase"), slots):
                cases.append((endpoint, target, allowlist, name, 1, first, "none"))
            # Alternate the casing across targets, allowlists, and the first slot
            # while retaining every combination of those factors and second slot.
            for (first_index, first), second in itertools.product(enumerate(slots), slots):
                name = ("canonical", "lowercase")[(positions[target] + allowlist_index + first_index) % 2]
                cases.append((endpoint, target, allowlist, name, 2, first, second))
    return cases


def expected(row, oracle):
    endpoint, target, allowlist, _, cardinality, first, _ = row
    admitted = cardinality == 1 and first in oracle["singletonByAllowlist"][allowlist]
    status = oracle["allowedStatusByTarget"][target] if admitted else oracle["deniedStatus"]
    reads = int(admitted and endpoint == "get-product")
    writes = int(admitted and target == "valid")
    return status, reads, writes, writes


def verify_projection(domain, approved):
    projection = domain["approvedProjection"]
    indexed = {case["id"]: case for case in approved}
    checked = []
    for endpoint, target in projection["defaultTargets"].items():
        for profile, slots in projection["profiles"].items():
            identity = f"AUTH-01/{endpoint}/{profile}"
            field_name = projection["fieldNameWhenPresent"] if slots else "none"
            first, second = (slots + ["none", "none"])[:2]
            row = (endpoint, target, projection["allowlist"], field_name, len(slots), first, second)
            case = indexed[identity]
            status, reads, writes, _ = expected(row, domain["oracle"])
            assert (status, bool(reads or writes), bool(writes)) == (
                case["status"], case["reachesHandler"], case["createsProduct"]
            ), identity
            checked.append(identity)
    assert len(indexed) == len(approved) == len(checked)
    # The original labeled tests execute separately even if the matrix picks the
    # opposite case spelling for a repeated-header representative.
    return sorted(checked)


def measure(domain, selected):
    factors = domain["factors"]
    keys = tuple(factors)
    # Enumerate the Cartesian product from the declared factors and apply only
    # the JSON constraints. This does not use the matrix-selection algorithm.
    feasible_rows = {
        row for row in itertools.product(*factors.values())
        if feasible(dict(zip(keys, row, strict=True)), domain["constraints"])
    }
    assert len(selected) == len(set(selected)) and set(selected) <= feasible_rows
    assert len(feasible_rows) == domain["boundedCounts"]["requests"]
    by_projection = []
    for positions in itertools.combinations(range(len(keys)), 4):
        required = {tuple(row[pos] for pos in positions) for row in feasible_rows}
        covered = {tuple(row[pos] for pos in positions) for row in selected}
        by_projection.append({
            "factors": [keys[pos] for pos in positions],
            "required": len(required),
            "covered": len(covered),
            "missing": len(required - covered),
        })
    required_count = sum(item["required"] for item in by_projection)
    covered_count = sum(item["covered"] for item in by_projection)
    assert covered_count == required_count, by_projection
    return {
        "strength": 4,
        "feasibleRows": len(feasible_rows),
        "selectedRows": len(selected),
        "requiredTuples": required_count,
        "coveredTuples": covered_count,
        "coveragePercent": round(100 * covered_count / required_count, 4),
        "byProjection": by_projection,
    }


def verified_inputs(plan):
    normalized_hashes = plan["canonicalLfInputHashes"]
    assert set(normalized_hashes) <= set(plan["inputs"])
    for path, digest in plan["inputs"].items():
        raw = (ROOT / path).read_bytes()
        raw_hash = hashlib.sha256(raw).hexdigest()
        normalized_hash = hashlib.sha256(raw.replace(b"\r\n", b"\n")).hexdigest()
        assert raw_hash == digest or normalized_hash == normalized_hashes.get(path, digest), path
    policy = plan["coveragePolicy"]
    policy_bytes = (ROOT / policy["path"]).read_bytes()
    assert hashlib.sha256(policy_bytes.replace(b"\r\n", b"\n")).hexdigest() == policy["sha256"]


def structured_coverage(plan, properties, sequences, domain):
    requirement_ids = re.findall(r"^## (AUTH-01-[A-Z][A-Z0-9-]*)$", REQUIREMENTS.read_text(encoding="utf-8"), re.M)
    assert len(requirement_ids) == len(set(requirement_ids)), "Duplicate AUTH-01 requirements"
    requirements = set(requirement_ids)
    model = read(MANIFEST)
    model_ids = {item["id"] for item in model["invariants"]}
    model_ids.update(item["id"] for item in model["temporalProperties"])
    model_ids.add(model["deadlock"]["id"])
    transitions = {item["id"] for item in model["transitions"]}
    mutations = {item["id"] for item in read(MODEL_REPORT)["mutations"]["evidence"]}
    obligations = {item["id"] for item in plan["obligations"]}
    assert len(obligations) == len(plan["obligations"])
    assert all(item["obligations"] and set(item["obligations"]) <= obligations
               for item in properties["properties"] + sequences["sequences"])
    mappings = plan["traceability"]
    results = {}
    for namespace, expected_ids in (
        ("requirements", requirements),
        ("modelObligations", model_ids),
        ("transitions", transitions),
        ("counterexamples", mutations),
    ):
        actual = mappings[namespace]
        assert set(actual) == expected_ids, (namespace, set(actual) ^ expected_ids)
        assert all(values and set(values) <= obligations for values in actual.values())
        results[namespace] = {"mapped": len(actual), "required": len(expected_ids)}
    boundaries = plan["boundaries"]
    assert len({item["id"] for item in boundaries}) == len(boundaries)
    assert all(item["obligations"] and set(item["obligations"]) <= obligations
               for item in boundaries)
    token_partitions = {value for item in boundaries for value in item.get("partitions", [])}
    assert set(domain["tokens"]) <= token_partitions
    results["boundaries"] = {"mapped": len(boundaries), "required": len(boundaries)}
    return results


def output(path, value, check=False, compact=False):
    if compact:
        lines = ['{', '  "schemaVersion": 1,',
                 f'  "fields": {json.dumps(value["fields"])},', '  "groups": [']
        for group_index, group in enumerate(value["groups"]):
            lines.extend(("    {", f'      "allowlist": {json.dumps(group["allowlist"])},',
                          '      "rows": ['))
            lines.extend(
                f"        {json.dumps(row, separators=(',', ':'))}"
                + ("," if index + 1 < len(group["rows"]) else "")
                for index, row in enumerate(group["rows"])
            )
            lines.extend(('      ]', "    }" + ("," if group_index + 1 < len(value["groups"]) else "")))
        lines.extend(("  ]", "}"))
        content = "\n".join(lines) + "\n"
    else:
        content = json.dumps(value, indent=2) + "\n"
    if check:
        assert path.read_text(encoding="utf-8") == content, f"Outdated artifact: {path.name}"
    else:
        path.write_text(content, encoding="utf-8", newline="\n")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    options = parser.parse_args()
    domain, approved = read(DOMAIN), read(APPROVED)
    cases = select(domain)
    coverage = measure(domain, cases)
    checked = verify_projection(domain, approved)
    plan = read(DESIGN / "test-plan.json")
    properties = read(DESIGN / "properties.json")
    sequences = read(DESIGN / "sequences.json")
    verified_inputs(plan)
    design_coverage = structured_coverage(plan, properties, sequences, domain)
    groups = []
    for allowlist, entries in itertools.groupby(cases, key=lambda row: row[2]):
        rows = [[*row[:2], *row[3:], *expected(row, domain["oracle"])] for row in entries]
        groups.append({"allowlist": allowlist, "rows": rows})
    fields = [key for key in domain["factors"] if key != "allowlist"]
    fields += ["status", "productReads", "rowDelta", "sequenceDelta"]
    output(DESIGN / "deterministic-cases.json", {"fields": fields, "groups": groups},
           check=options.check, compact=True)
    coverage["baselineApprovedRows"] = len(checked)
    baseline_tuples = measure_baseline(domain, approved)
    coverage["baselineOnCurrentDomain"] = {
        "coveredTuples": baseline_tuples,
        "requiredTuples": coverage["requiredTuples"],
        "coveragePercent": round(100 * baseline_tuples / coverage["requiredTuples"], 4),
        "interpretation": "Size of the old suite's symbolic projection in the new factor domain."
    }
    coverage["approvedProjectionIds"] = checked
    coverage["designObligations"] = design_coverage
    coverage["executionStatus"] = "pending"
    output(DESIGN / "design-coverage.json", coverage, check=options.check)
    print(f'{coverage["selectedRows"]} cases, {coverage["coveredTuples"]}/{coverage["requiredTuples"]} feasible 4-way tuples.')


def measure_baseline(domain, approved):
    projection = domain["approvedProjection"]
    rows = []
    for case in approved:
        slots = projection["profiles"][case["credential"]]
        name = projection["fieldNameWhenPresent"] if slots else "none"
        first, second = (slots + ["none", "none"])[:2]
        rows.append((case["endpoint"], projection["defaultTargets"][case["endpoint"]],
                     projection["allowlist"], name, len(slots), first, second))
    positions = itertools.combinations(range(len(domain["factors"])), 4)
    return sum(len({tuple(row[pos] for pos in subset) for row in rows}) for subset in positions)


if __name__ == "__main__":
    main()
