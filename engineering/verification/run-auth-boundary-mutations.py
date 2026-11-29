"""Check authorization observations and admitted storage in disposable builds."""

import argparse
import hashlib
import importlib.util
import json
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location("auth_mutations", Path(__file__).with_name("run-auth-mutations.py"))
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)

PROGRAM = "Products.Api/Program.cs"
ENDPOINTS = "Products.Api/Products/ProductEndpoints.cs"
ORDER = "FullyQualifiedName~Given_invalid_json_When_create_is_denied_or_authorized"
READ = "DisplayName~AUTH-01/get-product/valid|DisplayName~AUTH-01/get-product/missing"
WRITE = "DisplayName~AUTH-01/create-product/valid|DisplayName~AUTH-01/create-product/missing"
AUTHORIZATION = "app.UseAuthorization();"
MARKER = """app.Use(async (context, next) =>
{
    if (context.Request.Path == "/api/products" && HttpMethods.IsPost(context.Request.Method) &&
        context.User.Identity?.IsAuthenticated != true)
    {
        context.Response.ContentType = "application/x-auth-order-probe";
    }

    await next(context);
});"""
DENIAL_OBSERVATION = """app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/products") &&
        context.User.Identity?.IsAuthenticated != true)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(DbLoggerCategory.Database.Command.Name);
        logger.LogDebug(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuting,
            "Synthetic boundary observation. No database command is executed.");
    }

    await next(context);
});"""


def edit(source, old, new):
    if source.count(old) != 1:
        raise ValueError("Expected exactly one source anchor")
    return source.replace(old, new)


def verify(root, evidence, label, selected, outcomes, failure_marker=None, details_marker=None):
    log = evidence / f"{label}-build.log"
    if runner.execute(runner.BUILD, root, log) != 0:
        raise RuntimeError(f"{label} build failed. See {log}.")
    test_status, _ = runner.test(root, evidence, label, selected)
    expected_status = "Killed" if "Failed" in outcomes else "Passed"
    if test_status != expected_status:
        raise RuntimeError(f"{label} expected {expected_status}, observed {test_status}.")
    trx = evidence / f"{label}.trx"
    rows = ET.parse(trx).findall(".//{*}UnitTestResult")
    actual = sorted(row.get("outcome") for row in rows)
    if actual != sorted(outcomes):
        raise RuntimeError(f"{label} expected {outcomes}, observed {actual}.")
    for row in rows:
        if row.get("outcome") != "Failed":
            continue
        message = row.findtext(".//{*}Message", "")
        if failure_marker not in message or (details_marker and details_marker not in "".join(row.itertext())):
            raise RuntimeError(f"{label} did not fail at the expected assertion. See {trx}.")
    return {
        "testFilter": selected,
        "expectedFailure": failure_marker,
        "trxSha256": hashlib.sha256(trx.read_bytes()).hexdigest(),
        "results": [{"name": row.get("testName"), "outcome": row.get("outcome")} for row in rows],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path)
    args = parser.parse_args()
    evidence = args.evidence.resolve()
    evidence.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="auth-boundary-mutation-") as temp:
        root = Path(temp) / "workspace"
        runner.take_snapshot(root, None)
        if runner.execute(["dotnet", "restore", "Products.slnx"], root, evidence / "restore.log") != 0:
            raise RuntimeError("Restore failed")
        program = root / PROGRAM
        endpoints = root / ENDPOINTS
        original_program = program.read_text(encoding="utf-8")
        original_endpoints = endpoints.read_text(encoding="utf-8")
        results = {
            "original": verify(root, evidence, "original", "|".join((ORDER, READ, WRITE)), ["Passed"] * 6),
        }
        program.write_text(edit(original_program, AUTHORIZATION, f"{AUTHORIZATION}\n{MARKER}"), encoding="utf-8")
        results["markerAfter"] = verify(root, evidence, "marker-after", ORDER, ["Passed"] * 2)
        program.write_text(edit(original_program, AUTHORIZATION, f"{MARKER}\n{AUTHORIZATION}"), encoding="utf-8")
        results["markerBefore"] = verify(root, evidence, "marker-before", ORDER, ["Failed"] * 2,
                                        "Assert.Null()", "application/x-auth-order-probe")
        program.write_text(edit(original_program, AUTHORIZATION, f"{DENIAL_OBSERVATION}\n{AUTHORIZATION}"),
                           encoding="utf-8")
        results["denialObserver"] = verify(
            root, evidence, "denial-observer",
            "DisplayName~AUTH-01/get-product/missing|DisplayName~AUTH-01/create-product/missing",
            ["Failed"] * 2, "Assert.Equal()", "AssertDenied"
        )
        program.write_text(original_program, encoding="utf-8")
        lookup = "    {\n        var product = await database.Products.AsNoTracking()"
        extra_read = (
            "    {\n"
            "        await database.Products.AnyAsync(product => product.Id == id, cancellationToken);\n"
            "        var product = await database.Products.AsNoTracking()"
        )
        endpoints.write_text(edit(original_endpoints, lookup, extra_read), encoding="utf-8")
        results["extraAdmittedRead"] = verify(root, evidence, "extra-admitted-read", READ, ["Passed", "Failed"],
                                              "Assert.Equal()", "AssertFound")
        save = "        await database.SaveChangesAsync(cancellationToken);"
        rollback = (
            "        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);\n"
            f"{save}\n"
            "        await transaction.RollbackAsync(cancellationToken);"
        )
        endpoints.write_text(edit(original_endpoints, save, rollback), encoding="utf-8")
        results["rolledBackAdmittedWrite"] = verify(root, evidence, "rolled-back-admitted-write", WRITE,
                                                    ["Passed", "Failed"], "Assert.Equal()", "AssertStorage")
        report = {
            "sourceSha256": {
                path: hashlib.sha256((runner.ROOT / path).read_bytes()).hexdigest()
                for path in (PROGRAM, ENDPOINTS, "coverage-policy.yaml",
                             "Products.Api.Tests/ProductAuthenticationTests.cs",
                             "Products.Api.Tests/ProductAuthenticationContractTests.cs")
            },
            "results": results,
            "scope": [
                "The ordering mutant moves a harmless observation across the operating authorization gate.",
                "The denial observer emits a synthetic event without making a database call.",
                "Storage mutants affect admitted requests. Denied controls execute in the same mutant builds.",
            ],
        }
        (evidence / "outcomes.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print("Original and placement controls passed. Four fail-closed mutations detected.")


if __name__ == "__main__":
    main()
