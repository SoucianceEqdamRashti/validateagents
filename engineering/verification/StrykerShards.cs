#:property PublishAot=false
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

var shards = new Dictionary<string, string[]>(StringComparer.Ordinal);
string[] outcomes = ["Killed", "Timeout", "Survived", "NoCoverage"];
string[] unscored = ["Ignored", "CompileError"];
var jsonOptions = new JsonSerializerOptions { WriteIndented = true };

try
{
    if (args.Length < 2)
        throw new ArgumentException("Use plan <config>, config <config> <shard> <output>, or merge <config> <reports> <summary>.");
    var master = Read(args[1]);
    var partitionPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "stryker-shards.json");
    foreach (var (name, value) in Read(partitionPath).AsObject())
    {
        if (!Regex.IsMatch(name, @"\A[a-z][a-z0-9-]{0,39}\z") || value is not JsonArray group || group.Count == 0)
            throw new InvalidDataException($"Invalid shard name or empty shard in {partitionPath}: {name}.");
        shards.Add(name, group.Select(pattern => pattern!.GetValue<string>()).ToArray());
    }
    if (shards.Count == 0)
        throw new InvalidDataException("At least one mutation shard is required.");
    var settings = master["stryker-config"]!.AsObject();
    var patterns = settings["mutate"]!.AsArray().Select(value => value!.GetValue<string>()).ToArray();
    var assigned = shards.Values.SelectMany(value => value).ToArray();
    if (assigned.Any(pattern => !Regex.IsMatch(pattern, @"\A\*\*/(?:[A-Za-z0-9_.-]+/)+[A-Za-z0-9_.-]*\*?[A-Za-z0-9_.-]*\.cs\z") ||
        pattern.Split('/').Any(part => part is "." or "..")))
        throw new InvalidDataException("Shard patterns must start with **/, followed by literal directories and a C# filename with at most one wildcard.");
    if (assigned.Distinct(StringComparer.Ordinal).Count() != assigned.Length ||
        !patterns.Order(StringComparer.Ordinal).SequenceEqual(assigned.Order(StringComparer.Ordinal)))
        throw new InvalidDataException("Shard assignments must partition all configured mutate patterns exactly once.");
    var threshold = settings["thresholds"]!["break"]!.GetValue<int>();
    if (threshold is < 1 or > 100)
        throw new InvalidDataException("The main configuration must specify a positive integer break threshold.");
    if (!settings["reporters"]!.AsArray().Any(value => value?.GetValue<string>() == "json"))
        throw new InvalidDataException("The main configuration must retain native JSON reports.");

    switch (args[0])
    {
        case "plan" when args.Length == 2:
            Console.WriteLine(JsonSerializer.Serialize(new { include = shards.Keys.Select(shard => new { shard }) }));
            return 0;
        case "config" when args.Length == 4:
            settings["mutate"] = JsonSerializer.SerializeToNode(shards[args[2]]);
            settings["thresholds"]!["break"] = 0;
            File.WriteAllText(args[3], master.ToJsonString(jsonOptions) + "\n");
            return 0;
        case "merge" when args.Length >= 4:
            return Merge(threshold, args[2], args[3], args[4..]);
        default:
            throw new ArgumentException("Invalid Stryker shard arguments.");
    }
}
catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or JsonException or InvalidOperationException
    or KeyNotFoundException or NullReferenceException or FormatException)
{
    Console.Error.WriteLine($"Mutation evidence error: {error.Message}");
    return 1;
}

int Merge(int threshold, string artifacts, string summary, string[] options)
{
    var rules = new List<JsonNode>();
    string? baseline = null;
    string? diagnostics = null;
    int? throughAttempt = null;
    if (options.Length % 2 != 0)
        throw new ArgumentException("Each merge option needs a path.");
    for (var index = 0; index < options.Length; index += 2)
    {
        var path = options[index + 1];
        switch (options[index])
        {
            case "--baseline": baseline = path; break;
            case "--diagnostics": diagnostics = path; break;
            case "--through-attempt":
                if (!int.TryParse(path, NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) || attempt < 1)
                    throw new ArgumentException("The upper bound for report attempts must be positive.");
                throughAttempt = attempt;
                break;
            case "--critical":
                var declarations = Read(path).AsArray();
                if (declarations.Count == 0)
                    throw new InvalidDataException($"{path} must contain at least one critical mutation rule.");
                rules.AddRange(declarations.Select(rule => rule!));
                break;
            default: throw new ArgumentException($"Unknown merge option {options[index]}.");
        }
    }

    var rows = new List<string>
    {
        "| Scope | Killed | Timeout | Survived | No coverage | Total |",
        "| --- | ---: | ---: | ---: | ---: | ---: |"
    };
    var evidence = new Dictionary<Variant, Evidence>();
    var reportAttempts = new List<string>();
    string[]? testInventory = null;
    foreach (var shard in shards.Keys)
    {
        var artifact = SelectReport(artifacts, shard, throughAttempt);
        var path = Path.Combine(artifact.Directory, "mutation-report.json");
        reportAttempts.Add($"- {shard}: {artifact.Name}");
        var report = ReadReport(path, shard);
        if (testInventory is not null && !testInventory.SequenceEqual(report.Tests))
            throw new InvalidDataException($"Shard {shard} discovered a different test population.");
        testInventory = report.Tests;
        foreach (var item in report.Variants)
            if (!evidence.TryAdd(item.Key, item.Value))
                throw new InvalidDataException($"Shard {shard} repeats a native mutant from another shard.");
        rows.Add(Counts(shard, report.Variants.Values.Where(Scoreable).ToArray()));
    }

    var scored = evidence.Where(item => Scoreable(item.Value)).ToDictionary();
    if (scored.Count == 0)
        throw new InvalidDataException("No shard produced scoreable mutation evidence.");
    rows.Add(Counts("Combined", scored.Values.ToArray()));
    var killed = scored.Values.Count(item => item.Status == "Killed");
    var detected = killed + scored.Values.Count(item => item.Status == "Timeout");
    var passed = detected * 100L >= threshold * (long)scored.Count;
    var notes = new List<string>
    {
        "", $"Each shard discovered the same {testInventory!.Length} tests.",
        $"Combined score {Score(detected, scored.Count)}% ({detected}/{scored.Count}), required {threshold}%.",
        $"Score excluding timeout credit {Score(killed, scored.Count)}% ({killed}/{scored.Count})."
    };
    notes.AddRange(["", "Native reports used:", .. reportAttempts]);
    if (baseline is not null)
    {
        var comparison = ReadReport(baseline, null);
        if (!testInventory.SequenceEqual(comparison.Tests))
            throw new InvalidDataException("The unsharded report discovered a different test population.");
        var original = comparison.Variants.Where(item => Scoreable(item.Value)).ToDictionary();
        rows.Add(Counts("Unsharded", original.Values.ToArray()));
        var missing = original.Keys.Except(scored.Keys).Count();
        var added = scored.Keys.Except(original.Keys).Count();
        notes.Add($"Mutant identity comparison: {missing} missing, {added} added.");
        var transitions = original.Keys.Intersect(scored.Keys)
            .Select(key => (Before: original[key].Status, After: scored[key].Status))
            .Where(item => item.Before != item.After).GroupBy(item => item)
            .OrderBy(group => group.Key.Before).ThenBy(group => group.Key.After)
            .Select(group => $"{group.Key.Before} → {group.Key.After} ({group.Count()})").ToArray();
        if (transitions.Length > 0) notes.Add("Changed outcomes: " + string.Join(", ", transitions) + ".");
        var previousTimeouts = original.Where(item => item.Value.Status == "Timeout").Select(item => item.Key);
        var currentTimeouts = scored.Where(item => item.Value.Status == "Timeout").Select(item => item.Key);
        DescribeTimeouts("New timeouts", currentTimeouts.Except(previousTimeouts), notes);
        DescribeTimeouts("Previous timeouts no longer reported", previousTimeouts.Except(currentTimeouts), notes);
        passed &= missing == 0 && added == 0;
    }

    var critical = CheckRules(rules, evidence);
    passed &= critical.All(item => item.Passed);
    if (critical.Count > 0)
    {
        notes.AddRange(["", "### Critical mutations", "",
            "| Requirement | File | Result | Designated test |", "| --- | --- | --- | --- |"]);
        foreach (var item in critical)
        {
            var location = item.Variant is null ? Field(item.Rule, "file") : $"{item.Variant.File}:{item.Variant.Line}";
            notes.Add($"| {Escape(Field(item.Rule, "requirement"))} | {Code(location)} | {item.Outcome} | {Code(Field(item.Rule, "test"))} |");
        }
    }

    var marked = critical.Where(item => item.Variant is not null)
        .ToDictionary(item => item.Variant!, item => Field(item.Rule, "requirement"));
    var ordered = Sort(scored.Keys);
    notes.AddRange(["", "### Mutations needing review", ""]);
    var review = ordered.Where(variant => scored[variant].Status != "Killed").ToArray();
    foreach (var variant in review.Take(40))
    {
        var item = scored[variant];
        var risk = marked.ContainsKey(variant) ? "Critical" : "Aggregate only";
        notes.Add($"- **{risk} · {item.Status}** at {Code(variant.Location)} ({Escape(variant.Operator)})");
        notes.Add($"  - Replacement {Code(Regex.Replace(variant.Replacement.Trim(), @"\s+", " "))}");
        var tests = item.CoveredBy.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (tests.Length == 0) notes.Add("  - No covering test names recorded");
        else
        {
            notes.Add("  - Covering test candidates");
            notes.AddRange(tests.Take(3).Select(test => $"    - {Code(test)}"));
            if (tests.Length > 3) notes.Add($"    - {tests.Length - 3} more in the mutation diagnostics artifact");
        }
    }
    if (review.Length == 0) notes.Add("No scoreable mutation needs review.");
    if (review.Length > 40) notes.Add($"\nSee the mutation diagnostics artifact for all {review.Length} review outcomes.");
    if (diagnostics is not null)
    {
        var payload = new
        {
            critical = critical.Select(item => new { rule = item.Rule, outcome = item.Outcome, passed = item.Passed }),
            mutations = ordered.Select(variant =>
            {
                var item = scored[variant];
                return new
                {
                    file = variant.File, line = variant.Line, column = variant.Column,
                    endLine = variant.EndLine, endColumn = variant.EndColumn,
                    @operator = variant.Operator, replacement = variant.Replacement,
                    status = item.Status, selectionReason = item.Reason,
                    criticalRequirement = marked.GetValueOrDefault(variant),
                    coveredBy = item.CoveredBy.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
                    killedBy = item.KilledBy.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                };
            })
        };
        File.WriteAllText(diagnostics, JsonSerializer.Serialize(payload, jsonOptions) + "\n");
    }
    var verdict = passed ? "Mutation gate passed." : "Mutation gate failed.";
    File.AppendAllText(summary, string.Join('\n', rows.Concat(notes)) + $"\n\n{verdict}\n");
    Console.WriteLine(verdict);
    return passed ? 0 : 1;
}

static (string Directory, string Name) SelectReport(string artifacts, string shard, int? throughAttempt)
{
    var prefix = $"prod07-mutation-{shard}";
    if (throughAttempt is null)
        return (Path.Combine(artifacts, prefix), prefix);

    var attemptPrefix = prefix + "-attempt-";
    var candidates = Directory.EnumerateDirectories(artifacts).Select(path => (Directory: path, Name: Path.GetFileName(path)));
    // A single artifact is extracted directly into the destination by Actions.
    var marker = Path.Combine(artifacts, "artifact-name.txt");
    if (File.Exists(marker))
        candidates = candidates.Append((artifacts, File.ReadAllText(marker).Trim()));
    var latest = 0;
    (string Directory, string Name)? selected = null;
    foreach (var candidate in candidates)
    {
        if (!candidate.Name.StartsWith(attemptPrefix, StringComparison.Ordinal)) continue;
        var suffix = candidate.Name[attemptPrefix.Length..];
        if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) ||
            suffix != attempt.ToString(CultureInfo.InvariantCulture) || attempt < 1 || attempt > throughAttempt)
            continue;
        if (attempt == latest)
            throw new InvalidDataException($"More than one {shard} report was found for attempt {attempt}.");
        if (attempt < latest) continue;
        selected = candidate;
        latest = attempt;
    }
    return selected ?? throw new InvalidDataException($"No native {shard} report was found through attempt {throughAttempt}.");
}

Report ReadReport(string path, string? expectedShard)
{
    var report = Read(path);
    var root = Normalize(Field(report, "projectRoot")).TrimEnd('/');
    var files = report["files"]!.AsObject();
    var nativeTestFiles = report["testFiles"]!.AsObject();
    if (Field(report, "schemaVersion") != "2" || files.Count == 0 || nativeTestFiles.Count == 0 || root.Length == 0)
        throw new InvalidDataException($"{path} lacks the native Stryker v2 report data.");
    var names = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var file in nativeTestFiles)
        foreach (var test in file.Value!["tests"]!.AsArray())
            if (!names.TryAdd(Field(test!, "id"), Field(test!, "name")))
                throw new InvalidDataException($"{path} has a repeated native test ID.");
    if (names.Count == 0)
        throw new InvalidDataException($"{path} contains no discovered tests.");
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var variants = new Dictionary<Variant, Evidence>();
    foreach (var (raw, file) in files)
    {
        var relative = Normalize(raw);
        if (relative.StartsWith(root + "/", StringComparison.Ordinal))
            relative = relative[(root.Length + 1)..];
        if (relative.Length == 0 || relative.StartsWith('/') || relative.Split('/')[0].Contains(':') ||
            relative.Split('/').Contains("..") || !seen.Add(relative))
            throw new InvalidDataException($"{path} has an invalid or repeated file path {raw}.");
        var owner = Owner(relative);
        foreach (var native in file!["mutants"]!.AsArray())
        {
            var mutant = native!;
            var status = Field(mutant, "status");
            var owned = owner is not null && (expectedShard is null || owner == expectedShard);
            if (unscored.Contains(status) && !owned) continue;
            if (!outcomes.Contains(status) && !unscored.Contains(status))
                throw new InvalidDataException($"{path} contains an incomplete or unknown status {status}.");
            if (!owned)
                throw new InvalidDataException($"{path} includes a scoreable mutant outside its scope in {relative}.");
            var start = mutant["location"]!["start"]!;
            var end = mutant["location"]!["end"]!;
            var variant = new Variant(relative, Point(start, "line"), Point(start, "column"),
                Point(end, "line"), Point(end, "column"), Field(mutant, "mutatorName"), mutant["replacement"]!.GetValue<string>());
            string[] Resolve(string key) => mutant[key]?.AsArray().Select(value => names[value!.GetValue<string>()]).ToArray() ?? [];
            var item = new Evidence(status, mutant["statusReason"]?.GetValue<string>() ?? "",
                Resolve("coveredBy"), Resolve("killedBy"), file["source"]?.GetValue<string>() ?? "");
            if (!variants.TryAdd(variant, item))
                throw new InvalidDataException($"{path} repeats a native mutant in {relative}.");
        }
    }
    return new(variants, names.Values.Order(StringComparer.Ordinal).ToArray());
}

List<Critical> CheckRules(List<JsonNode> rules, Dictionary<Variant, Evidence> evidence)
{
    var checkedSelectors = new HashSet<(string, string, string, string, string)>();
    var results = new List<Critical>();
    foreach (var rule in rules)
    {
        var requirement = Field(rule, "requirement");
        var path = Field(rule, "file");
        var source = Field(rule, "source");
        var operation = Field(rule, "operator");
        var replacement = rule["replacement"]!.GetValue<string>();
        var context = rule["context"]?.GetValue<string>() ?? "";
        var test = Field(rule, "test");
        if (Owner(path) is null || !checkedSelectors.Add((path, source, operation, replacement, context)))
            throw new InvalidDataException($"Duplicate or out-of-scope critical mutation rule for {requirement}.");
        var matches = evidence.Where(item => item.Key.File == path && item.Key.Operator == operation &&
            item.Key.Replacement == replacement && MatchesSource(item.Key, item.Value.Source, source, context)).ToArray();
        if (matches.Length != 1)
        {
            results.Add(new(rule, null, $"Expected one native variant, found {matches.Length}", false));
            continue;
        }
        var (variant, match) = matches[0];
        if (match.Status == "Ignored" && match.Reason == "Removed by since filter" && match.CoveredBy.Contains(test))
        {
            results.Add(new(rule, variant, "Outside this affected run with designated coverage", true));
            continue;
        }
        var designated = match.KilledBy.Contains(test);
        results.Add(new(rule, variant, match.Status == "Killed" && !designated ? "Killed without the designated test" : match.Status,
            match.Status == "Killed" && designated));
    }
    return results;
}

static bool MatchesSource(Variant variant, string file, string expected, string context)
{
    var lines = file.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    if (variant.EndLine > lines.Length || variant.Line > variant.EndLine) return false;
    var span = lines[(variant.Line - 1)..variant.EndLine];
    span[^1] = span[^1][..Math.Min(span[^1].Length, variant.EndColumn - 1)];
    span[0] = span[0][Math.Min(span[0].Length, variant.Column - 1)..];
    return string.Join('\n', span) == expected &&
        string.Join('\n', lines[Math.Max(0, variant.Line - 6)..variant.EndLine]).Contains(context, StringComparison.Ordinal);
}

string? Owner(string path)
{
    var owners = shards.Where(pair => pair.Value.Any(pattern =>
        Regex.IsMatch(path, @"(?:^|/)" + Regex.Escape(pattern[3..]).Replace(@"\*", "[^/]*") + "$",
            RegexOptions.CultureInvariant))).Select(pair => pair.Key).ToArray();
    return owners.Length > 1 ? throw new InvalidDataException($"{path} belongs to more than one shard.") : owners.SingleOrDefault();
}

bool Scoreable(Evidence item) => outcomes.Contains(item.Status);
string Counts(string label, Evidence[] items) =>
    $"| {label} | {string.Join(" | ", outcomes.Select(status => items.Count(item => item.Status == status)))} | {items.Length} |";
static string Score(int count, int total) => (count * 100d / total).ToString("F2", CultureInfo.InvariantCulture);
static string Escape(string value) => WebUtility.HtmlEncode(value).Replace("|", "&#124;");
static string Code(string value) => $"<code>{Escape(value)}</code>";
static string Normalize(string value) => string.Join('/', value.Replace('\\', '/').Split('/').Where(part => part != "."));
static JsonNode Read(string path) => JsonNode.Parse(File.ReadAllText(path)) ?? throw new InvalidDataException($"Empty JSON in {path}.");
static string Field(JsonNode value, string name) =>
    value[name]?.GetValue<string>() is { Length: > 0 } result ? result : throw new InvalidDataException($"Missing or empty field {name}.");
static int Point(JsonNode value, string name) =>
    value[name]!.GetValue<int>() is var point && point > 0 ? point : throw new InvalidDataException("Invalid mutation location.");
static Variant[] Sort(IEnumerable<Variant> items) => items.OrderBy(item => item.File, StringComparer.Ordinal)
    .ThenBy(item => item.Line).ThenBy(item => item.Column).ThenBy(item => item.EndLine).ThenBy(item => item.EndColumn)
    .ThenBy(item => item.Operator, StringComparer.Ordinal).ThenBy(item => item.Replacement, StringComparer.Ordinal).ToArray();

static void DescribeTimeouts(string title, IEnumerable<Variant> items, List<string> notes)
{
    var variants = Sort(items);
    if (variants.Length == 0) return;
    notes.AddRange(["", title, ""]);
    notes.AddRange(variants.Select(item => $"- {Code(item.Location)} ({Escape(item.Operator)})"));
}

record Variant(string File, int Line, int Column, int EndLine, int EndColumn, string Operator, string Replacement)
{
    public string Location => $"{File}:{Line}:{Column}";
}
record Evidence(string Status, string Reason, string[] CoveredBy, string[] KilledBy, string Source);
record Report(Dictionary<Variant, Evidence> Variants, string[] Tests);
record Critical(JsonNode Rule, Variant? Variant, string Outcome, bool Passed);
