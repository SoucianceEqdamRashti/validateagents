"""Build the offline report from the two native TLC DOT exports and Pele SVG."""

import gzip
import html
import json
import re
import sys
from collections import defaultdict, deque
from pathlib import Path

REPORT = Path(__file__).resolve().parent
NODE = re.compile(r'^(-?\d+) \[label=("(?:\\.|[^"\\])*")(.*)\]')
EDGE = re.compile(r'^(-?\d+) -> (-?\d+) \[label="([^"]*)"')
STUTTER = re.compile(r'^(-?\d+) -> (-?\d+) \[style="dashed"\]')
PHASES = {"idle": "idle", "claimed": "holding an attempt", "confirmed": "confirmation received",
          "uncertainAccepted": "accepted with uncertain confirmation", "retry": "failed or uncertain"}
REQUEST_STAGES = {"new": "waiting", "allowed": "allowed to proceed", "rejected": "rejected at admission",
                  "denied": "rejection recorded", "lost": "lost the version race",
                  "committed": "committed", "rolledBack": "rolled back"}
ACTIONS = {"Init": "Starting snapshot", "Read": "Check the request and read the current version",
           "Prepare": "Prepare the write in the transaction",
           "Commit": "Save the product update and its event together",
           "Rollback": "Abort the transaction before saving either change",
           "Lose": "Reject the write because the version changed", "Reject": "Record the rejection",
           "PublisherMode": "Change publisher availability", "Claim": "Claim the pending event",
           "Mature": "Make the event eligible for another attempt", "Observe": "Receive a publisher outcome",
           "Resolve": "Settle the publish attempt", "Crash": "Stop the worker before settlement",
           "Idle": "Wait without changing state", "Implicit stutter": "Remain in the same state"}


def state_fields(label):
    fields = {}
    for field in label.removeprefix('/\\ ').split('\n/\\ '):
        name, value = field.split(' = ', 1)
        value = ' '.join(value.split())
        fields[name] = value.replace('<< ', '<<').replace(' >>', '>>')
    return fields


def read_pilot(path):
    states, edges, initial = {}, defaultdict(list), []
    for line in path.read_text(encoding="utf-8").splitlines():
        if match := EDGE.match(line):
            source, target, action = match.groups()
            edges[source].append((target, action))
        elif match := STUTTER.match(line):
            source, target = match.groups()
            edges[source].append((target, "Implicit stutter"))
        elif match := NODE.match(line):
            key, label, style = match.groups()
            states[key] = state_fields(json.loads(label))
            if "style = filled" in style:
                initial.append(key)
    assert len(states) == 300 and len(initial) == 1
    assert sum(map(len, edges.values())) == 2450
    assert all(target in states for outgoing in edges.values() for target, _ in outgoing)
    return states, edges, initial[0]


def walk(states, edges, initial, stages):
    """Find a shortest concrete path through the ordered action predicates."""
    queue = deque([(initial, 0, [(initial, "Init")])])
    visited = {(initial, 0)}
    while queue:
        source, stage, path = queue.popleft()
        if stage == len(stages):
            return path
        expected, accepts = stages[stage]
        for target, action in edges[source]:
            next_stage = stage + int(action == expected and accepts(states[source], states[target]))
            if (target, next_stage) not in visited:
                visited.add((target, next_stage))
                queue.append((target, next_stage, path + [(target, action)]))
    raise ValueError(f"No concrete witness for {stages}")


def any_state(_before, _after):
    return True


def fields(**values):
    return lambda _before, after: all(after[name] == value for name, value in values.items())


def same_outbox(before, after):
    return all(before[key] == after[key] for key in ("rows", "owner", "eligible", "done"))


def full_witnesses(path):
    """Use TLC's first-discovery edges to recover short, concrete full-model traces."""
    parent, targets, initial = {}, {}, None
    open_graph = gzip.open if path.suffix == ".gz" else open
    with open_graph(path, "rt", encoding="utf-8") as lines:
        for line in lines:
            if match := EDGE.match(line):
                source, target, action = match.groups()
                if source != target:
                    parent.setdefault(target, (source, action))
            elif match := NODE.match(line):
                key, raw, style = match.groups()
                if "style = filled" in style:
                    initial = key
                if '"lost' not in raw and 'version = 2' not in raw:
                    continue
                state = state_fields(json.loads(raw))
                if state["version"] == "1" and '"lost"' in state["requests"] and '"committed"' in state["requests"]:
                    targets.setdefault("competing", key)
                if state["version"] == "2" and state["done"] == "{1, 2}":
                    targets.setdefault("two-events", key)
            if len(targets) == 2:
                break
    assert initial is not None and len(targets) == 2
    witnesses = {}
    for name, key in targets.items():
        reverse = []
        while key != initial:
            source, action = parent[key]
            reverse.append((key, action))
            key = source
        witnesses[name] = [(initial, "Init"), *reversed(reverse)]
    needed = {key for path in witnesses.values() for key, _ in path}
    states = {}
    with open_graph(path, "rt", encoding="utf-8") as lines:
        for line in lines:
            if (match := NODE.match(line)) and match[1] in needed:
                states[match[1]] = state_fields(json.loads(match[2]))
                if len(states) == len(needed):
                    break
    assert set(states) == needed
    return states, witnesses


def snapshot(state):
    """Translate the model's values for the reviewer while retaining raw state separately."""
    version = int(state["version"])
    published = set(map(int, re.findall(r"\d+", state["done"])))
    eligible = set(map(int, re.findall(r"\d+", state["eligible"])))
    owners = list(map(int, re.findall(r"\d+", state["owner"])))
    event_status = []
    for event in range(1, version + 1):
        worker = owners[event - 1]
        if event in published:
            status = "published"
        elif worker:
            status = f"claimed by worker {worker}"
            if event in eligible:
                status += ", eligible to reclaim"
        elif event in eligible:
            status = "ready to claim"
        else:
            status = "waiting to retry"
        event_status.append(f"Event {event} {status}")
    request_stages = re.findall(r'stage \|-> "([^"]+)"', state["requests"])
    request = ", ".join(f"Request {index}: {REQUEST_STAGES[stage]}"
                        for index, stage in enumerate(request_stages, 1))
    if state["prepared"] != "0":
        request = request.replace(f"Request {state['prepared']}: allowed to proceed",
                                  f"Request {state['prepared']}: write staged in the transaction")
    workers = [f"Worker {index}: {PHASES[phase]}" + (f" for event {event}" if int(event) else "")
               for index, (event, phase) in enumerate(
                   re.findall(r'event \|-> (\d+), phase \|-> "([^"]+)"', state["work"]), 1)]
    attempted = re.findall(r"\d+", state["attempted"])
    return {"Product": f"Saved version {version}",
            "Outbox": "; ".join(event_status) if event_status else "No saved events",
            "Requests": request, "Workers": "; ".join(workers),
            "Attempts": ", ".join(f"Event {event} attempted" for event in attempted) if attempted else "No attempts recorded",
            "Publisher": "Available" if state["mode"] == '"up"' else "Unavailable"}


def describe_snapshots(snapshots):
    labels = {key: f"{s['Product']} · {s['Outbox']} · Publisher {s['Publisher'].lower()}"
              for key, s in snapshots.items()}
    for field in ("Requests", "Workers", "Attempts"):
        groups = defaultdict(list)
        for key, label in labels.items():
            groups[label].append(key)
        for keys in groups.values():
            if len({snapshots[key][field] for key in keys}) > 1:
                for key in keys:
                    labels[key] = f"{snapshots[key][field]} · {labels[key]}"
    assert len(set(labels.values())) == len(snapshots)
    return labels


def describe_action(action, before, state):
    if action == "PublisherMode":
        return "Publisher becomes available" if state["mode"] == '"up"' else "Publisher becomes unavailable"
    if action == "Claim":
        return f"Worker {state['owner'].strip('<>')} takes the lease" if ',' not in state["owner"] else ACTIONS[action]
    if action == "Observe":
        if state["work"].count('"confirmed"') > before["work"].count('"confirmed"'):
            return "Worker receives positive confirmation"
        if state["work"].count('"uncertainAccepted"') > before["work"].count('"uncertainAccepted"'):
            return "Publisher accepts the send, but the worker lacks confirmation"
    if action == "Resolve":
        if state["done"] != before["done"]:
            return "Current worker records the event as published"
        if same_outbox(before, state):
            return "Worker clears its attempt without changing the outbox"
        return "Worker leaves the event pending for retry"
    return ACTIONS[action]


def render_steps(path, states, pilot=True):
    rows = []
    previous = {}
    previous_summary = {}
    for index, (key, action) in enumerate(path):
        state = states[key]
        summary = snapshot(state)
        changed = [(name, value) for name, value in summary.items() if previous_summary.get(name) != value]
        if action in {"Prepare", "Rollback"}:
            changed += [(name, summary[name] + " (unchanged)") for name in ("Product", "Outbox")]
        changes = "".join(f"<dt>{html.escape(name)}</dt><dd>{html.escape(value)}</dd>" for name, value in changed)
        values = "\n".join(f"{name} = {value}" for name, value in state.items())
        link = f'<a href="#concrete" data-state="{key}">Explore this snapshot</a>' if pilot else ""
        change_text = f'<dl class="facts">{changes}</dl>' if changes else '<p>The displayed values stay the same.</p>'
        rows.append(f'<li><strong>{html.escape(describe_action(action, previous, state))}</strong>'
                    f'{change_text}<details class="raw"><summary>Model details</summary>'
                    f'<p>TLA+ action: <code>{html.escape(action)}</code></p><pre>{html.escape(values)}</pre>{link}</details></li>')
        previous = state
        previous_summary = summary
    return '<ol class="steps">' + "".join(rows) + '</ol>'


def playback(path, states):
    steps = []
    before = {}
    for key, action in path:
        state = states[key]
        summary = snapshot(state)
        outbox = summary["Outbox"]
        workers = [worker.split(": ", 1)[1] for worker in summary["Workers"].split("; ")]
        steps.append({
            "title": describe_action(action, before, state),
            "values": {"Product": summary["Product"], "Outbox": outbox, "Worker 1": workers[0],
                       "Worker 2": workers[1], "Publisher": summary["Publisher"], "Request": summary["Requests"]},
        })
        before = state
    return steps


def main(pilot, full, full_log):
    states, edges, initial = read_pilot(pilot)
    read = ("Read", lambda _, after: '"allowed"' in after["requests"])
    prepare = ("Prepare", any_state)
    commit = ("Commit", fields(version="1"))
    claim = ("Claim", fields(owner="<<1>>"))
    up = ("PublisherMode", fields(mode='"up"'))
    confirmation = ("Observe", lambda _, after: 'phase |-> "confirmed"' in after["work"])
    publish = ("Resolve", fields(done="{1}"))
    committed = [read, prepare, commit]
    dispatch = [*committed, up, claim]
    scenarios = {
        "commit": committed,
        "rollback": [read, prepare, ("Rollback", fields(version="0", rows=states[initial]["rows"]))],
        "publish": [*dispatch, confirmation, publish],
        "uncertain": [*dispatch, ("Observe", lambda _, after: 'phase |-> "uncertainAccepted"' in after["work"]),
                      ("Resolve", fields(done="{}", owner="<<0>>", eligible="{}"))],
        "handoff": [*dispatch, ("Mature", fields(owner="<<1>>", eligible="{1}")),
                    ("Claim", fields(owner="<<2>>")),
                    ("Observe", lambda before, after: before["owner"] == "<<2>>" and
                     '[event |-> 1, phase |-> "confirmed"], [event |-> 1, phase |-> "claimed"]' in after["work"]),
                    ("Resolve", lambda before, after: before["owner"] == "<<2>>" and
                     'phase |-> "confirmed"' in before["work"] and same_outbox(before, after)
                     and after["work"].endswith('[event |-> 1, phase |-> "claimed"]>>'))],
        "recover": [*committed, claim, ("Crash", fields(work=states[initial]["work"], owner="<<1>>", eligible="{}")),
                    ("Mature", fields(eligible="{1}")), ("Claim", fields(owner="<<2>>")),
                    up, confirmation, publish],
    }
    paths = {name: walk(states, edges, initial, stages) for name, stages in scenarios.items()}
    inserts = {name: render_steps(path, states) for name, path in paths.items()}
    inserts["playback"] = json.dumps({name: playback(path, states) for name, path in paths.items()}
                                     ).replace("<", "\\u003c")
    full_states, full_paths = full_witnesses(full)
    inserts.update({name: render_steps(path, full_states, pilot=False) for name, path in full_paths.items()})

    log = full_log.read_text(encoding="utf-8", errors="replace")
    assert "Model checking completed. No error has been found." in log
    distinct = re.findall(r"([0-9][0-9,.]*) distinct states found, 0 states left on queue", log)[-1]
    inserts["full-count"] = f'{int(re.sub(r"\D", "", distinct)):,}'
    rendered = pilot.resolve().parent
    inserts["svg"] = (rendered / "chart.svg").read_text(encoding="utf-8")
    inserts["overview-svg"] = (rendered / "overview.svg").read_text(encoding="utf-8")
    snapshots = {key: snapshot(state) for key, state in states.items()}
    inserts["graph"] = json.dumps({"initial": initial, "states": states, "edges": edges,
                                   "snapshots": snapshots, "labels": describe_snapshots(snapshots),
                                   "actions": ACTIONS},
                                  separators=(",", ":")).replace("<", "\\u003c")
    template = (REPORT / "report-template.html").read_text(encoding="utf-8")
    output = re.sub(r"@@([a-z-]+)@@", lambda match: inserts[match[1]], template)
    (REPORT / "review.html").write_text(output, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main(*map(Path, sys.argv[1:]))
