#:property PublishAot=false
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args.Length != 3)
    throw new ArgumentException("Supply the pilot DOT, full DOT or DOT.gz, and full TLC log.");

var node = new Regex("""^(-?\d+) \[label=("(?:\\.|[^"\\])*")(.*)\]""");
var edge = new Regex("""^(-?\d+) -> (-?\d+) \[label="([^"]*)\u0022""");
var stutter = new Regex("""^(-?\d+) -> (-?\d+) \[style="dashed"\]""");
var actions = new Dictionary<string, string>
{
    ["Init"] = "Starting snapshot", ["Read"] = "Check the request and read the current version",
    ["Prepare"] = "Prepare the write in the transaction", ["Commit"] = "Save the product update and its event together",
    ["Rollback"] = "Abort the transaction before saving either change", ["Lose"] = "Reject the write because the version changed",
    ["Reject"] = "Record the rejection", ["PublisherMode"] = "Change publisher availability", ["Claim"] = "Claim the pending event",
    ["Mature"] = "Make the event eligible for another attempt", ["Observe"] = "Receive a publisher outcome",
    ["Resolve"] = "Settle the publish attempt", ["Crash"] = "Stop the worker before settlement",
    ["Idle"] = "Wait without changing state", ["Implicit stutter"] = "Remain in the same state"
};
var phases = new Dictionary<string, string>
{
    ["idle"] = "idle", ["claimed"] = "holding an attempt", ["confirmed"] = "confirmation received",
    ["uncertainAccepted"] = "accepted with uncertain confirmation", ["retry"] = "failed or uncertain"
};
var requestStages = new Dictionary<string, string>
{
    ["new"] = "waiting", ["allowed"] = "allowed to proceed", ["rejected"] = "rejected at admission",
    ["denied"] = "rejection recorded", ["lost"] = "lost the version race", ["committed"] = "committed", ["rolledBack"] = "rolled back"
};

var (states, edges, initial) = ReadPilot(args[0]);
var read = new Stage("Read", (_, after) => after["requests"].Contains("\"allowed\""));
var prepare = new Stage("Prepare", (_, _) => true);
var claim = new Stage("Claim", Fields(("owner", "<<1>>")));
var available = new Stage("PublisherMode", Fields(("mode", "\"up\"")));
var confirm = new Stage("Observe", (_, after) => after["work"].Contains("phase |-> \"confirmed\""));
var publish = new Stage("Resolve", Fields(("done", "{1}")));
Stage[] committed = [read, prepare, new("Commit", Fields(("version", "1")))];
Stage[] dispatch = [.. committed, available, claim];
var scenarios = new Dictionary<string, Stage[]>
{
    ["commit"] = committed,
    ["rollback"] = [read, prepare, new("Rollback", Fields(("version", "0"), ("rows", states[initial]["rows"])))],
    ["publish"] = [.. dispatch, confirm, publish],
    ["uncertain"] = [.. dispatch, new("Observe", (_, after) => after["work"].Contains("phase |-> \"uncertainAccepted\"")),
        new("Resolve", Fields(("done", "{}"), ("owner", "<<0>>"), ("eligible", "{}")))],
    ["handoff"] = [.. dispatch, new("Mature", Fields(("owner", "<<1>>"), ("eligible", "{1}"))),
        new("Claim", Fields(("owner", "<<2>>"))),
        new("Observe", (before, after) => before["owner"] == "<<2>>" &&
            after["work"].Contains("[event |-> 1, phase |-> \"confirmed\"], [event |-> 1, phase |-> \"claimed\"]")),
        new("Resolve", (before, after) => before["owner"] == "<<2>>" && before["work"].Contains("phase |-> \"confirmed\"")
            && SameOutbox(before, after) && after["work"].EndsWith("[event |-> 1, phase |-> \"claimed\"]>>", StringComparison.Ordinal))],
    ["recover"] = [.. committed, claim, new("Crash", Fields(("work", states[initial]["work"]), ("owner", "<<1>>"), ("eligible", "{}"))),
        new("Mature", Fields(("eligible", "{1}"))), new("Claim", Fields(("owner", "<<2>>"))), available, confirm, publish]
};
var paths = scenarios.ToDictionary(item => item.Key, item => Walk(states, edges, initial, item.Value));
var inserts = paths.ToDictionary(item => item.Key, item => RenderSteps(item.Value, states, true));
inserts["playback"] = JsonSerializer.Serialize(paths.ToDictionary(item => item.Key, item => Playback(item.Value, states)));
var (fullStates, witnesses) = ReadFullWitnesses(args[1]);
foreach (var (name, path) in witnesses) inserts[name] = RenderSteps(path, fullStates, false);

var log = File.ReadAllText(args[2]);
Require(log.Contains("Model checking completed. No error has been found."), "The full TLC log must report success.");
var counts = Regex.Matches(log, @"([0-9][0-9,.]*) distinct states found, 0 states left on queue");
Require(counts.Count != 0, "The full TLC log does not report a final state count.");
inserts["full-count"] = long.Parse(Regex.Replace(counts[^1].Groups[1].Value, @"\D", "")).ToString("N0", CultureInfo.InvariantCulture);
var rendered = Path.GetDirectoryName(Path.GetFullPath(args[0]))!;
inserts["svg"] = File.ReadAllText(Path.Combine(rendered, "chart.svg"));
inserts["overview-svg"] = File.ReadAllText(Path.Combine(rendered, "overview.svg"));
var snapshots = states.ToDictionary(item => item.Key, item => Snapshot(item.Value));
var labels = snapshots.ToDictionary(item => item.Key,
    item => $"{item.Value["Product"]} · {item.Value["Outbox"]} · Publisher {item.Value["Publisher"].ToLowerInvariant()}");
foreach (var field in new[] { "Requests", "Workers", "Attempts" })
    foreach (var group in labels.GroupBy(item => item.Value).Select(group => group.Select(item => item.Key).ToArray()).ToArray())
        if (group.Select(key => snapshots[key][field]).Distinct().Count() > 1)
            foreach (var key in group) labels[key] = $"{snapshots[key][field]} · {labels[key]}";
Require(labels.Values.Distinct().Count() == snapshots.Count, "Pilot snapshot labels must be unique.");
inserts["graph"] = JsonSerializer.Serialize(new { initial, states,
    edges = edges.ToDictionary(item => item.Key, item => item.Value.Select(edge => new[] { edge.Key, edge.Action })),
    snapshots, labels, actions });
var template = File.ReadAllText("report-template.html");
File.WriteAllText("review.html", Regex.Replace(template, "@@([a-z-]+)@@", match => inserts[match.Groups[1].Value]));

(Dictionary<string, Dictionary<string, string>> States, Dictionary<string, List<Step>> Edges, string Initial) ReadPilot(string file)
{
    var pilotStates = new Dictionary<string, Dictionary<string, string>>();
    var pilotEdges = new Dictionary<string, List<Step>>();
    var starts = new List<string>();
    foreach (var line in File.ReadLines(file))
    {
        if (edge.Match(line) is { Success: true } match)
            AddEdge(Group(match, 1), Group(match, 2), Group(match, 3));
        else if (stutter.Match(line) is { Success: true } repeat)
            AddEdge(Group(repeat, 1), Group(repeat, 2), "Implicit stutter");
        else if (node.Match(line) is { Success: true } item)
        {
            var key = Group(item, 1);
            pilotStates.Add(key, ReadState(Group(item, 2)));
            if (Group(item, 3).Contains("style = filled")) starts.Add(key);
        }
    }
    Require(pilotStates.Count == 300 && starts.Count == 1, "The pilot must contain 300 states and one initial state.");
    Require(pilotEdges.Values.Sum(list => list.Count) == 2450 &&
        pilotEdges.Values.SelectMany(list => list).All(step => pilotStates.ContainsKey(step.Key)), "Invalid pilot transitions.");
    return (pilotStates, pilotEdges, starts[0]);

    void AddEdge(string source, string target, string action)
    {
        if (!pilotEdges.TryGetValue(source, out var outgoing)) pilotEdges[source] = outgoing = [];
        outgoing.Add(new(target, action));
    }
}

(Dictionary<string, Dictionary<string, string>> States, Dictionary<string, Step[]> Witnesses) ReadFullWitnesses(string file)
{
    var parent = new Dictionary<string, Step>();
    var targets = new Dictionary<string, string>();
    string? start = null;
    foreach (var line in ReadGraph(file))
    {
        if (edge.Match(line) is { Success: true } relation && Group(relation, 1) != Group(relation, 2))
            parent.TryAdd(Group(relation, 2), new(Group(relation, 1), Group(relation, 3)));
        else if (node.Match(line) is { Success: true } match)
        {
            var key = Group(match, 1);
            var raw = Group(match, 2);
            if (Group(match, 3).Contains("style = filled")) start = key;
            if (!raw.Contains("\"lost") && !raw.Contains("version = 2")) continue;
            var state = ReadState(raw);
            if (state["version"] == "1" && state["requests"].Contains("\"lost\"") && state["requests"].Contains("\"committed\""))
                targets.TryAdd("competing", key);
            if (state["version"] == "2" && state["done"] == "{1, 2}") targets.TryAdd("two-events", key);
        }
        if (targets.Count == 2) break;
    }
    Require(start is not null && targets.Count == 2, "The full graph must include both concrete witnesses.");
    var result = new Dictionary<string, Step[]>();
    foreach (var (name, target) in targets)
    {
        var key = target;
        var reverse = new List<Step>();
        var seen = new HashSet<string>();
        while (key != start)
        {
            Require(seen.Add(key), "TLC first-discovery edges contain a loop.");
            var step = parent[key];
            reverse.Add(new(key, step.Action));
            key = step.Key;
        }
        result.Add(name, [new(start!, "Init"), .. Enumerable.Reverse(reverse)]);
    }
    var needed = result.Values.SelectMany(path => path).Select(step => step.Key).ToHashSet();
    var found = new Dictionary<string, Dictionary<string, string>>();
    foreach (var line in ReadGraph(file))
    {
        if (node.Match(line) is { Success: true } match && needed.Contains(Group(match, 1)))
            found.Add(Group(match, 1), ReadState(Group(match, 2)));
        if (found.Count == needed.Count) break;
    }
    Require(found.Count == needed.Count, "The full graph lacks state details for a witness.");
    return (found, result);
}

static IEnumerable<string> ReadGraph(string file)
{
    using var input = File.OpenRead(file);
    using Stream stream = file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(input, CompressionMode.Decompress) : input;
    using var reader = new StreamReader(stream);
    while (reader.ReadLine() is { } line) yield return line;
}

static Dictionary<string, string> ReadState(string dotLabel)
{
    var label = JsonSerializer.Deserialize<string>(dotLabel)!;
    if (label.StartsWith("/\\ ", StringComparison.Ordinal)) label = label[3..];
    return label.Split(@"\n/\ ").ToDictionary(field => field[..field.IndexOf(" = ", StringComparison.Ordinal)],
        field => Regex.Replace(field[(field.IndexOf(" = ", StringComparison.Ordinal) + 3)..].Trim(), @"\s+", " ")
            .Replace("<< ", "<<").Replace(" >>", ">>"));
}

static Step[] Walk(Dictionary<string, Dictionary<string, string>> graphStates, Dictionary<string, List<Step>> graphEdges,
    string start, Stage[] stages)
{
    var queue = new Queue<(string Source, int Stage, Step[] Path)>();
    var visited = new HashSet<(string, int)> { (start, 0) };
    queue.Enqueue((start, 0, [new(start, "Init")]));
    while (queue.TryDequeue(out var position))
    {
        if (position.Stage == stages.Length) return position.Path;
        var stage = stages[position.Stage];
        foreach (var step in graphEdges[position.Source])
        {
            var next = position.Stage + (step.Action == stage.Action &&
                stage.Accepts(graphStates[position.Source], graphStates[step.Key]) ? 1 : 0);
            if (visited.Add((step.Key, next))) queue.Enqueue((step.Key, next, [.. position.Path, step]));
        }
    }
    throw new InvalidDataException("No concrete witness satisfies the ordered action predicates.");
}

Dictionary<string, string> Snapshot(Dictionary<string, string> state)
{
    var version = int.Parse(state["version"], CultureInfo.InvariantCulture);
    var published = Numbers(state["done"]).ToHashSet();
    var eligible = Numbers(state["eligible"]).ToHashSet();
    var owners = Numbers(state["owner"]).ToArray();
    var events = Enumerable.Range(1, version).Select(id =>
    {
        var owner = owners[id - 1];
        var status = published.Contains(id) ? "published" : owner != 0
            ? $"claimed by worker {owner}" + (eligible.Contains(id) ? ", eligible to reclaim" : "")
            : eligible.Contains(id) ? "ready to claim" : "waiting to retry";
        return $"Event {id} {status}";
    }).ToArray();
    var requests = string.Join(", ", Regex.Matches(state["requests"], """stage \|-> "([^"]+)\u0022""")
        .Select((match, index) => $"Request {index + 1}: {requestStages[Group(match, 1)]}"));
    if (state["prepared"] != "0")
        requests = requests.Replace($"Request {state["prepared"]}: allowed to proceed",
            $"Request {state["prepared"]}: write staged in the transaction");
    var workers = Regex.Matches(state["work"], """event \|-> (\d+), phase \|-> "([^"]+)\u0022""")
        .Select((match, index) => $"Worker {index + 1}: {phases[Group(match, 2)]}" +
            (Group(match, 1) == "0" ? "" : $" for event {Group(match, 1)}"));
    var attempts = Numbers(state["attempted"]).Select(id => $"Event {id} attempted").ToArray();
    return new()
    {
        ["Product"] = $"Saved version {version}", ["Outbox"] = events.Length == 0 ? "No saved events" : string.Join("; ", events),
        ["Requests"] = requests, ["Workers"] = string.Join("; ", workers),
        ["Attempts"] = attempts.Length == 0 ? "No attempts recorded" : string.Join(", ", attempts),
        ["Publisher"] = state["mode"] == "\"up\"" ? "Available" : "Unavailable"
    };
}

string DescribeAction(string action, Dictionary<string, string> before, Dictionary<string, string> state)
{
    if (action == "PublisherMode") return state["mode"] == "\"up\"" ? "Publisher becomes available" : "Publisher becomes unavailable";
    if (action == "Claim" && !state["owner"].Contains(',')) return $"Worker {state["owner"].Trim('<', '>')} takes the lease";
    if (action == "Observe")
    {
        if (Regex.Matches(state["work"], "\"confirmed\"").Count > Regex.Matches(before["work"], "\"confirmed\"").Count)
            return "Worker receives positive confirmation";
        if (Regex.Matches(state["work"], "\"uncertainAccepted\"").Count > Regex.Matches(before["work"], "\"uncertainAccepted\"").Count)
            return "Publisher accepts the send, but the worker lacks confirmation";
    }
    if (action == "Resolve")
        return state["done"] != before["done"] ? "Current worker records the event as published" : SameOutbox(before, state)
            ? "Worker clears its attempt without changing the outbox" : "Worker leaves the event pending for retry";
    return actions[action];
}

string RenderSteps(Step[] path, Dictionary<string, Dictionary<string, string>> graph, bool pilot)
{
    var result = new StringBuilder("<ol class=\"steps\">");
    var previous = new Dictionary<string, string>();
    var previousSummary = new Dictionary<string, string>();
    foreach (var (key, action) in path)
    {
        var state = graph[key];
        var summary = Snapshot(state);
        var changed = summary.Where(item => previousSummary.GetValueOrDefault(item.Key) != item.Value).ToList();
        if (action is "Prepare" or "Rollback")
            changed.AddRange(new[] { "Product", "Outbox" }.Select(name => KeyValuePair.Create(name, summary[name] + " (unchanged)")));
        var details = string.Concat(changed.Select(item => $"<dt>{Html(item.Key)}</dt><dd>{Html(item.Value)}</dd>"));
        var modelValues = string.Join('\n', state.Select(item => $"{item.Key} = {item.Value}"));
        result.Append($"<li><strong>{Html(DescribeAction(action, previous, state))}</strong>");
        result.Append(changed.Count == 0 ? "<p>The displayed values stay the same.</p>" : $"<dl class=\"facts\">{details}</dl>");
        result.Append($"<details class=\"raw\"><summary>Model details</summary><p>TLA+ action: <code>{Html(action)}</code></p><pre>{Html(modelValues)}</pre>");
        if (pilot) result.Append($"<a href=\"#concrete\" data-state=\"{key}\">Explore this snapshot</a>");
        result.Append("</details></li>");
        previous = state;
        previousSummary = summary;
    }
    return result.Append("</ol>").ToString();
}

IEnumerable<object> Playback(Step[] path, Dictionary<string, Dictionary<string, string>> graph)
{
    var before = new Dictionary<string, string>();
    foreach (var (key, action) in path)
    {
        var state = graph[key];
        var summary = Snapshot(state);
        var workers = summary["Workers"].Split("; ").Select(worker => worker.Split(": ", 2)[1]).ToArray();
        yield return new { title = DescribeAction(action, before, state), values = new Dictionary<string, string>
        {
            ["Product"] = summary["Product"], ["Outbox"] = summary["Outbox"], ["Worker 1"] = workers[0],
            ["Worker 2"] = workers[1], ["Publisher"] = summary["Publisher"], ["Request"] = summary["Requests"]
        }};
        before = state;
    }
}

static Func<Dictionary<string, string>, Dictionary<string, string>, bool> Fields(params (string Name, string Value)[] values) =>
    (_, after) => values.All(item => after[item.Name] == item.Value);
static bool SameOutbox(Dictionary<string, string> before, Dictionary<string, string> after) =>
    new[] { "rows", "owner", "eligible", "done" }.All(key => before[key] == after[key]);
static IEnumerable<int> Numbers(string value) => Regex.Matches(value, @"\d+").Select(match => int.Parse(match.Value, CultureInfo.InvariantCulture));
static string Group(Match match, int index) => match.Groups[index].Value;
static string Html(string value) => WebUtility.HtmlEncode(value);
static void Require(bool expected, string message)
{
    if (!expected) throw new InvalidDataException(message);
}

record Step(string Key, string Action);
record Stage(string Action, Func<Dictionary<string, string>, Dictionary<string, string>, bool> Accepts);
