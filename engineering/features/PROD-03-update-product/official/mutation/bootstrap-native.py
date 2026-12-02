"""Rehydrate WSL temporary campaign files without changing the frozen Stryker invocation."""

import json
import subprocess
import sys
from importlib import import_module
from pathlib import Path
from time import perf_counter

sys.dont_write_bytecode = True
native = import_module('run-native')


def main(name):
    plan = native.literal.read_json(native.OUTPUT / 'plan.json')
    native.literal.verify_inputs(native.ROOT, plan['inputs'])
    snapshot = native.literal.read_json(native.OUTPUT / 'campaign-snapshot.json')['inputs']
    workspace = Path((native.OUTPUT / 'linux-workspace.txt').read_text().strip())
    if (workspace.name != 'snapshot' or workspace.parent.parent != Path('/tmp')
            or not workspace.parent.name.startswith('prod03-official-native-')):
        raise ValueError(f'Unexpected workspace boundary: {workspace}')
    restored = False
    started = native.now()
    elapsed = perf_counter()
    restore = ['dotnet', 'restore', native.TEST_PROJECT, '--source', str(native.CACHE)]
    if not workspace.exists():
        workspace.parent.mkdir(exist_ok=True)
        native.literal.copy_snapshot(native.ROOT, workspace, snapshot)
        with (native.OUTPUT / f'{name}-bootstrap-restore.log').open('xb') as log:
            subprocess.run(restore, cwd=workspace, env=native.environment(workspace), stdout=log,
                           stderr=subprocess.STDOUT, timeout=120, check=True)
        restored = True
    native.literal.verify_inputs(workspace, snapshot)
    native.literal.write_json(native.OUTPUT / f'{name}-bootstrap.json', {
        'workspace': str(workspace), 'recreated': restored, 'inputCount': len(snapshot), 'startedAtUtc': started,
        'finishedAtUtc': native.now(), 'elapsedSeconds': round(perf_counter() - elapsed, 3),
        'restoreCommand': restore if restored else None,
    })
    return native.run(name)


if __name__ == '__main__':
    sys.exit(main(sys.argv[1]))
