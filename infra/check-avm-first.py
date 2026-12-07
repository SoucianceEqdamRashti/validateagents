"""Fail when a local module deploys resources covered by a published Bicep AVM."""

import argparse
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
import csv
import io
import json
from pathlib import Path
import re
import subprocess
import sys
from urllib.request import urlopen


ROOT = Path(__file__).resolve().parents[1]
CATALOG = "https://raw.githubusercontent.com/Azure/Azure-Verified-Modules/refs/heads/main/docs/static/module-indexes/BicepResourceModules.csv"
RULE = "AVM-001"


def published_modules(text):
    rows = csv.DictReader(io.StringIO(text.lstrip("\ufeff")))
    fields = {"ProviderNamespace", "ResourceType", "ModuleName", "ModuleStatus"}
    if not fields.issubset(rows.fieldnames or []):
        raise ValueError("the AVM catalog is missing required columns")
    modules = defaultdict(set)
    for row in rows:
        status = row["ModuleStatus"]
        if status in {"Proposed", "Deprecated"}:
            continue
        if status not in {"Available", "Orphaned"}:
            raise ValueError(f"unrecognised AVM catalog status {status!r}")
        resource_type = f"{row['ProviderNamespace']}/{row['ResourceType']}"
        module = row["ModuleName"]
        if not re.fullmatch(r"[\w.]+(?:/[\w-]+)+", resource_type) or not re.fullmatch(r"avm/res(?:/[a-z0-9-]+)+", module or ""):
            raise ValueError(f"invalid published resource module record for {resource_type}")
        modules[resource_type.casefold()].add(module)
    if not modules:
        raise ValueError("the AVM catalog contains no published resource modules")
    return modules


def read_rpc_message(stream):
    headers = {}
    while (line := stream.readline()) != b"\r\n":
        if not line:
            raise ValueError("Bicep closed its JSON-RPC output before responding")
        key, value = line.split(b":", 1)
        headers[key.lower()] = value.strip()
    length = int(headers[b"content-length"])
    payload = stream.read(length)
    if len(payload) != length:
        raise ValueError("Bicep returned an incomplete JSON-RPC response")
    return json.loads(payload)


def inspect_files(bicep, root, files, entrypoints):
    """Use Bicep's deployment graph for canonical resource types and source locations."""
    with subprocess.Popen([bicep, "jsonrpc", "--stdio"], cwd=root,
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process, ThreadPoolExecutor(1) as reader:
        request_id = 0

        def call(method, path):
            nonlocal request_id
            request_id += 1
            payload = json.dumps({
                "jsonrpc": "2.0", "id": request_id, "method": f"bicep/{method}",
                "params": {"path": str(root / path)},
            }).encode()
            process.stdin.write(f"Content-Length: {len(payload)}\r\n\r\n".encode() + payload)
            process.stdin.flush()
            try:
                reply = reader.submit(read_rpc_message, process.stdout).result(timeout=60)
            except TimeoutError as error:
                raise ValueError(f"{path}: Bicep {method} timed out") from error
            if reply.get("id") != request_id or "error" in reply:
                raise ValueError(f"{path}: Bicep {method} failed: {reply.get('error', 'unexpected response ID')}")
            return reply["result"]

        try:
            graphs = {path: call("getDeploymentGraph", path)["nodes"] for path in files}
            local = local_modules(root, graphs, entrypoints)
            # A deployment graph can be partial for invalid Bicep. Compile the governed files
            # so an empty or unresolved graph cannot hide a local resource declaration.
            for path in sorted(local.intersection(graphs)):
                compiled = call("compile", path)
                if not compiled["success"]:
                    errors = "; ".join(diagnostic["message"] for diagnostic in compiled["diagnostics"]
                                       if diagnostic.get("level", "").lower() == "error")
                    raise ValueError(f"{path}: Bicep compilation failed{': ' + errors if errors else ''}")
            return local, graphs
        finally:
            if process.poll() is None:
                process.kill()


def local_modules(root, graphs, entrypoints):
    local = set(graphs) - entrypoints
    for path, nodes in graphs.items():
        for node in nodes:
            if node["type"] != "<module>":
                continue
            source = node["relativePath"]
            if source.startswith(("br:", "br/", "ts:", "ts/")):
                continue
            target = ((root / path).parent / source).resolve().relative_to(root).as_posix()
            if target not in graphs and (not target.lower().endswith(".json") or not (root / target).is_file()):
                raise ValueError(f"{path}: local module {source} is missing from the repository inventory")
            local.add(target)
    return local


def arm_resources(resources, parent=""):
    for resource in resources.values() if isinstance(resources, dict) else resources:
        resource_type = resource["type"]
        if resource_type.startswith("["):
            raise ValueError("a local ARM module has a resource type that cannot be checked statically")
        if parent and "." not in resource_type.split("/", 1)[0]:
            resource_type = f"{parent}/{resource_type}"
        if not resource.get("existing", False):
            yield resource_type
        yield from arm_resources(resource.get("resources", []), resource_type)
        template = resource.get("properties", {}).get("template", {})
        yield from arm_resources(template.get("resources", []))


def findings(root, graphs, local, modules):
    for path in sorted(local):
        if path in graphs:
            resources = [
                (node["type"], f"{path}:{node['range']['start']['line'] + 1}")
                for node in graphs[path] if node["type"] != "<module>" and not node["isExisting"]
            ]
        else:
            template = json.loads((root / path).read_text(encoding="utf-8-sig"))
            resources = [(resource_type, path) for resource_type in arm_resources(template["resources"])]
        for resource_type, location in resources:
            replacements = modules.get(resource_type.casefold())
            if replacements:
                choices = ", ".join(f"br/public:{module}:<version>" for module in sorted(replacements))
                yield f"{location}: {RULE}: local module creates {resource_type}. Use a pinned published AVM ({choices})."


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--bicep", default="bicep", help="Path to the Bicep CLI executable.")
    args = parser.parse_args()
    try:
        paths = subprocess.check_output(
            ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", ":(glob,icase)**/*.bicep"], cwd=ROOT,
        ).decode("utf-8").split("\0")
        files = sorted({path for path in paths if path and (ROOT / path).is_file()})
        policy = json.loads((ROOT / "governance/avm-first.json").read_text(encoding="utf-8"))
        entrypoints = set(policy["deploymentEntryPoints"])
        if policy["ruleId"] != RULE or not entrypoints or not entrypoints.issubset(files):
            raise ValueError("the AVM policy must reference existing deployment entry points")
        with urlopen(CATALOG, timeout=20) as response:
            catalog = response.read(2_000_001)
        if len(catalog) > 2_000_000:
            raise ValueError("the AVM catalog exceeds the response size limit")
        modules = published_modules(catalog.decode("utf-8-sig"))
        local, graphs = inspect_files(args.bicep, ROOT, files, entrypoints)
        violations = list(findings(ROOT, graphs, local, modules))
    except (OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError) as error:
        print(f"{RULE}: evaluation failed: {error}", file=sys.stderr)
        return 2
    for violation in violations:
        print(violation, file=sys.stderr)
    print(f"{RULE}: checked {len(local)} local modules against {len(modules)} published AVM resource types; {len(violations)} violations.")
    return int(bool(violations))


if __name__ == "__main__":
    raise SystemExit(main())
