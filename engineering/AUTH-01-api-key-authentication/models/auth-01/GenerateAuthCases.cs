#:property PublishAot=false
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

var root = Directory.GetCurrentDirectory();
var model = Path.Combine(root, "engineering/AUTH-01-api-key-authentication/models/auth-01");
var fixtures = Path.Combine(root, "Products.Api.Tests/Support/Authentication/Fixtures");
var domain = Read(Path.Combine(model, "domain.json"));
var factors = domain["factors"]!.AsObject();
var oracle = domain["oracle"]!;
var keys = factors.Select(pair => pair.Key).ToArray();
var selected = Select().ToArray();
var fixturePath = Path.Combine(fixtures, "deterministic-cases.json");
var approved = Read(Path.Combine(fixtures, "AUTH-01.json")).AsArray();
var approvedIds = VerifyProjection();
var plan = Read(Path.Combine(model, "test-plan.json"));
VerifyInputs();
var designCoverage = StructuredCoverage();
var report = Measure();
var check = false;
string? reportPath = null;
for (var index = 0; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--check": check = true; break;
        case "--report" when index + 1 < args.Length: reportPath = args[++index]; break;
        default: throw new ArgumentException($"Unknown AUTH-01 case generation option {args[index]}.");
    }
}

var fields = keys.Where(key => key != "allowlist").Concat(["status", "productReads", "rowDelta", "sequenceDelta"]);
var lines = new List<string>
{
    "{", "  \"schemaVersion\": 1,", "  \"fields\": [" + string.Join(", ", fields.Select(Json)) + "],", "  \"groups\": ["
};
var groups = selected.GroupBy(row => row.Allowlist).ToArray();
for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
{
    var group = groups[groupIndex];
    lines.AddRange(["    {", $"      \"allowlist\": {Json(group.Key)},", "      \"rows\": ["]);
    var rows = group.Select(row =>
    {
        var (status, reads, writes) = Expected(row);
        return Json(new object[] { row.Endpoint, row.Target, row.Name, row.Count, row.First, row.Second, status, reads, writes, writes });
    }).ToArray();
    lines.AddRange(rows.Select((row, index) => "        " + row + (index + 1 < rows.Length ? "," : "")));
    lines.AddRange(["      ]", "    }" + (groupIndex + 1 < groups.Length ? "," : "")]);
}
lines.AddRange(["  ]", "}"]);
var fixture = string.Join('\n', lines) + "\n";
if (check)
    Require(File.ReadAllText(fixturePath).Replace("\r\n", "\n") == fixture, $"Outdated artifact: {fixturePath}");
else
    File.WriteAllText(fixturePath, fixture);
if (reportPath is not null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
    File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}
Console.WriteLine($"{report.selectedRows} cases, {report.coveredTuples}/{report.requiredTuples} feasible 4-way tuples.");

IEnumerable<Row> Select()
{
    var slots = Strings(factors["first"]).Where(token => token != "none").ToArray();
    var targets = Strings(factors["target"]).ToArray();
    var names = new[] { "canonical", "lowercase" };
    foreach (var (allowlist, allowlistIndex) in Strings(factors["allowlist"]).Select((value, index) => (value, index)))
        foreach (var endpoint in Strings(factors["endpoint"]))
            foreach (var (target, targetIndex) in targets.Select((value, index) => (value, index)))
            {
                if ((endpoint == "create-product") != (target is "valid" or "invalid")) continue;
                yield return new(endpoint, target, allowlist, "none", 0, "none", "none");
                foreach (var name in names)
                    foreach (var first in slots)
                        yield return new(endpoint, target, allowlist, name, 1, first, "none");
                foreach (var (first, index) in slots.Select((value, index) => (value, index)))
                    foreach (var second in slots)
                        yield return new(endpoint, target, allowlist, names[(targetIndex + allowlistIndex + index) % 2], 2, first, second);
            }
}

(int Status, int Reads, int Writes) Expected(Row row)
{
    var admitted = row.Count == 1 && Strings(oracle["singletonByAllowlist"]![row.Allowlist]).Contains(row.First);
    var status = admitted ? oracle["allowedStatusByTarget"]![row.Target]!.GetValue<int>() : oracle["deniedStatus"]!.GetValue<int>();
    return (status, admitted && row.Endpoint == "get-product" ? 1 : 0, admitted && row.Target == "valid" ? 1 : 0);
}

string[] VerifyProjection()
{
    var projection = domain["approvedProjection"]!;
    var indexed = approved.ToDictionary(value => Text(value!["id"]), value => value!);
    var checkedIds = new List<string>();
    foreach (var (endpoint, target) in projection["defaultTargets"]!.AsObject())
        foreach (var (profile, declaredSlots) in projection["profiles"]!.AsObject())
        {
            var id = $"AUTH-01/{endpoint}/{profile}";
            var slots = Strings(declaredSlots).ToArray();
            var padded = slots.Concat(["none", "none"]).ToArray();
            var (status, reads, writes) = Expected(new(endpoint, Text(target), Text(projection["allowlist"]),
                slots.Length == 0 ? "none" : Text(projection["fieldNameWhenPresent"]), slots.Length, padded[0], padded[1]));
            var item = indexed[id];
            Require(status == item["status"]!.GetValue<int>() && (reads != 0 || writes != 0) == item["reachesHandler"]!.GetValue<bool>()
                && (writes != 0) == item["createsProduct"]!.GetValue<bool>(), $"Projection mismatch for {id}.");
            checkedIds.Add(id);
        }
    Require(indexed.Count == approved.Count && indexed.Count == checkedIds.Count, "Approved projection count mismatch.");
    return checkedIds.Order(StringComparer.Ordinal).ToArray();
}

void VerifyInputs()
{
    var hashes = plan["canonicalLfInputHashes"]!.AsObject();
    var inputs = plan["inputs"]!.AsObject();
    Require(hashes.All(item => inputs.ContainsKey(item.Key)), "Canonical hash has no corresponding input.");
    foreach (var (path, digest) in inputs)
    {
        var bytes = File.ReadAllBytes(Path.Combine(root, path));
        var canonical = Text(hashes[path] ?? digest);
        Require(Hash(bytes) == Text(digest) || Hash(Canonical(bytes)) == canonical, $"Input hash mismatch: {path}.");
    }
    var policy = plan["coveragePolicy"]!;
    Require(Hash(Canonical(File.ReadAllBytes(Path.Combine(root, Text(policy["path"]))))) == Text(policy["sha256"]),
        "Coverage policy hash mismatch.");
}

Dictionary<string, object> StructuredCoverage()
{
    var requirementsFile = Path.Combine(root, "engineering/AUTH-01-api-key-authentication/requirements.md");
    var requirementIds = Regex.Matches(File.ReadAllText(requirementsFile), @"(?m)^## (AUTH-01-[A-Z][A-Z0-9-]*)\r?$")
        .Select(match => match.Groups[1].Value).ToArray();
    var requirements = Unique(requirementIds, "requirements");
    var manifest = Read(Path.Combine(model, "manifest.json"));
    var modelObligations = Items(manifest["invariants"]).Concat(Items(manifest["temporalProperties"]))
        .Select(item => Text(item["id"])).Append(Text(manifest["deadlock"]!["id"])).ToHashSet(StringComparer.Ordinal);
    var transitions = Ids(manifest["transitions"], "model transitions");
    var mutations = Read(Path.Combine(model, "mutation-plan.json"));
    Require(mutations["schemaVersion"]!.GetValue<int>() == 1, "Unsupported model mutation plan.");
    var mutationIds = Ids(mutations["mutations"], "model mutation IDs");
    Require(mutationIds.Count > 0, "Missing model mutations.");
    var obligations = Ids(plan["obligations"], "test obligations");
    var properties = Read(Path.Combine(fixtures, "properties.json"));
    var sequences = Read(Path.Combine(model, "sequences.json"));
    foreach (var item in Items(properties["properties"]).Concat(Items(sequences["sequences"])))
        ValidateReferences(item["obligations"]);
    var results = new Dictionary<string, object>();
    foreach (var (category, expected) in new (string, HashSet<string>)[]
    {
        ("requirements", requirements), ("modelObligations", modelObligations),
        ("transitions", transitions), ("counterexamples", mutationIds)
    })
    {
        var actual = plan["traceability"]![category]!.AsObject();
        Require(expected.SetEquals(actual.Select(item => item.Key)), $"Traceability mismatch in {category}.");
        foreach (var (_, references) in actual) ValidateReferences(references);
        results.Add(category, new { mapped = actual.Count, required = expected.Count });
    }
    var boundaries = Ids(plan["boundaries"], "boundaries");
    var partitions = Items(plan["boundaries"]).SelectMany(item =>
    {
        ValidateReferences(item["obligations"]);
        return item["partitions"] is null ? [] : Strings(item["partitions"]);
    }).ToHashSet(StringComparer.Ordinal);
    Require(partitions.IsSupersetOf(domain["tokens"]!.AsObject().Select(item => item.Key)), "Token boundary coverage incomplete.");
    results.Add("boundaries", new { mapped = boundaries.Count, required = boundaries.Count });
    return results;

    void ValidateReferences(JsonNode? value)
    {
        var references = Strings(value).ToArray();
        Require(references.Length > 0 && obligations.IsSupersetOf(references), "Missing or unknown test obligations.");
    }
}

Coverage Measure()
{
    // Enumerate the declared product of factors independently of the case selection.
    var product = factors.Aggregate((IEnumerable<JsonNode?[]>)new[] { Array.Empty<JsonNode?>() },
        (rows, factor) => rows.SelectMany(row => factor.Value!.AsArray().Select(value => row.Append(value).ToArray())));
    var feasible = product.Where(values => Feasible(values)).Select(values => new Row(
        Text(values[0]), Text(values[1]), Text(values[2]), Text(values[3]), values[4]!.GetValue<int>(), Text(values[5]), Text(values[6])))
        .ToHashSet();
    Require(feasible.IsSupersetOf(selected) && selected.Distinct().Count() == selected.Length &&
        feasible.Count == domain["boundedCounts"]!["requests"]!.GetValue<int>(), "Feasible or selected case count mismatch.");
    var projections = new List<Projection>();
    for (var a = 0; a < keys.Length - 3; a++)
        for (var b = a + 1; b < keys.Length - 2; b++)
            for (var c = b + 1; c < keys.Length - 1; c++)
                for (var d = c + 1; d < keys.Length; d++)
                {
                    (object, object, object, object) Project(Row row)
                    {
                        var values = row.Values;
                        return (values[a], values[b], values[c], values[d]);
                    }
                    var required = feasible.Select(Project).ToHashSet();
                    var covered = selected.Select(Project).ToHashSet();
                    var missing = required.Except(covered).Count();
                    Require(missing == 0, $"Incomplete four-way coverage for {keys[a]}, {keys[b]}, {keys[c]}, {keys[d]}.");
                    projections.Add(new([keys[a], keys[b], keys[c], keys[d]], required.Count, covered.Count, missing));
                }
    var requiredTotal = projections.Sum(item => item.required);
    var coveredTotal = projections.Sum(item => item.covered);
    return new(4, feasible.Count, selected.Length, requiredTotal, coveredTotal,
        Math.Round(100d * coveredTotal / requiredTotal, 4), projections, approvedIds, designCoverage);
}

bool Feasible(JsonNode?[] values)
{
    foreach (var rule in Items(domain["constraints"]))
    {
        JsonNode? Value(string key) => values[Array.IndexOf(keys, key)];
        if (!JsonNode.DeepEquals(Value(Text(rule["factor"])), rule["value"])) continue;
        if (AsPairs(rule["equals"]).Any(item => !JsonNode.DeepEquals(Value(item.Key), item.Value)) ||
            AsPairs(rule["excludes"]).Any(item => JsonNode.DeepEquals(Value(item.Key), item.Value)) ||
            AsPairs(rule["allowed"]).Any(item => !Items(item.Value).Any(value => JsonNode.DeepEquals(Value(item.Key), value))))
            return false;
    }
    return true;
}

static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static byte[] Canonical(byte[] bytes) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n"));
static JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(path))!;
static string Text(JsonNode? value) => value!.GetValue<string>();
static IEnumerable<JsonNode> Items(JsonNode? value) => value!.AsArray().Select(item => item!);
static IEnumerable<string> Strings(JsonNode? value) => Items(value).Select(Text);
static IEnumerable<KeyValuePair<string, JsonNode?>> AsPairs(JsonNode? value) => value is null ? [] : value.AsObject();
static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonFormatting.Compact);
static void Require(bool expected, string message)
{
    if (!expected) throw new InvalidDataException(message);
}
static HashSet<string> Unique(IEnumerable<string> values, string label)
{
    var array = values.ToArray();
    var result = array.ToHashSet(StringComparer.Ordinal);
    Require(result.Count == array.Length, $"Duplicate {label}.");
    return result;
}
static HashSet<string> Ids(JsonNode? value, string label) => Unique(Items(value).Select(item => Text(item["id"])), label);

record Row(string Endpoint, string Target, string Allowlist, string Name, int Count, string First, string Second)
{
    public object[] Values => [Endpoint, Target, Allowlist, Name, Count, First, Second];
}
record Projection(string[] factors, int required, int covered, int missing);
record Coverage(int strength, int feasibleRows, int selectedRows, int requiredTuples, int coveredTuples,
    double coveragePercent, List<Projection> byProjection, string[] approvedProjectionIds, Dictionary<string, object> designObligations);


static class JsonFormatting
{
    public static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
