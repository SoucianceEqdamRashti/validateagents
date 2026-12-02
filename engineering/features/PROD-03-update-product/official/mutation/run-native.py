"""Prepare PROD-03's frozen mutation inputs and run the pinned Stryker CLI."""

import json
import os
import platform
import shlex
import shutil
import subprocess
import sys
import tempfile
from datetime import datetime, timezone
from pathlib import Path
from time import perf_counter

sys.dont_write_bytecode = True

OUTPUT = Path(__file__).resolve().parent
ROOT = OUTPUT.parents[4]
REL = OUTPUT.relative_to(ROOT).as_posix()
OFFICIAL = OUTPUT.parent
FEATURE = OFFICIAL.parent
SKILLS = ROOT.parent.parent / 'codex-local-config' / 'skills'
SCRIPTS = SKILLS / 'dotnet-test/skills/code-testing/scripts'
sys.path.insert(0, str(SCRIPTS))

from importlib import import_module

literal = import_module('Invoke-LiteralMutation')

TOOL = Path.home() / '.local/share/validateagents-auth-refactor-tools/dotnet-stryker'
CACHE = Path.home() / '.nuget/packages'
HISTORICAL = ROOT / 'TestResults/reverification-mutation/final-broad-perTest/reports/mutation-report.json'
SOURCE_SNAPSHOT = OFFICIAL / 'final-source-snapshot.json'
SCOPE = [f'Products.Api/Products/{name}.cs' for name in (
    'ProductContracts', 'ProductEndpoints', 'ProductPreconditions', 'ProductsDbContext',
)]
TEST_PROJECT = 'Products.Api.Tests/Products.Api.Tests.csproj'
TEST_SOURCES = [f'Products.Api.Tests/{name}.cs' for name in ('ProductEndpointsTests', 'ProductUpdateTests')]
SIDECAR = 'Products.Api.Tests/Products.Api.Tests.uniqueid'
GROUPS = {
    'recover-outer-blocks': ('86', '111', '117', '120', '134', '168'),
    'recover-inner-blocks': ('138', '146', '153', '165', '182'),
}
CRITICAL = {
    'UPD-MUT-VALID': ('110', 'UPD-VALID', 'Given_data_at_the_bounds_When_put_runs_Then_only_valid_data_is_stored'),
    'UPD-MUT-PRECONDITION': ('159', 'UPD-TOKEN', 'Given_conditional_headers_When_put_runs_Then_only_an_exact_strong_match_is_accepted'),
    'UPD-MUT-CAS': ('124', 'UPD-RACE', 'Given_two_writers_at_one_version_When_postgres_unblocks_Then_one_wins'),
    'UPD-MUT-ATOMIC': ('125', 'UPD-COMMIT', 'Given_new_values_and_body_id_When_put_matches_Then_only_the_route_row_advances'),
}
TEST_FILTER = ('(FullyQualifiedName~ProductUpdateTests|FullyQualifiedName~ProductOpenApiTests|'
               'FullyQualifiedName~ProductPersistenceTests)&FullyQualifiedName!~Given_generated')
CONFIG = {'test-runner': 'mtp', 'coverage-analysis': 'perTest', 'timeout-ratio': 3,
          'additional-timeout': 30000, 'concurrency': 4, 'configuration': 'Release',
          'project': 'Products.Api.csproj',
          'test-case-filter': TEST_FILTER, 'mutation-level': 'Standard',
          'reporters': ['json', 'dots'], 'verbosity': 'info'}


def now():
    return datetime.now(timezone.utc).isoformat()


def project_path(path):
    return path.relative_to(ROOT).as_posix()


def exact_inputs(paths):
    return {path: literal.digest(ROOT / path) for path in sorted(set(paths))}


def environment(workspace):
    return dict(os.environ, UseMicrosoftTestingPlatformRunner='true', NuGetAudit='false',
                DOTNET_CLI_TELEMETRY_OPTOUT='1', TESTINGPLATFORM_TELEMETRY_OPTOUT='1',
                CustomAfterMicrosoftCommonTargets=str(workspace / REL / 'test-assembly-identity.targets'),
                NO_COLOR='1')


def probe(command):
    return subprocess.check_output(command, cwd=ROOT, text=True, timeout=30).strip()


def installed_versions():
    sdk = probe(['dotnet', '--version'])
    dotnet = Path(shutil.which('dotnet')).resolve().parent
    csc = dotnet / 'sdk' / sdk / 'Roslyn/bincore/csc.dll'
    runtime = [line.split()[1] for line in probe(['dotnet', '--list-runtimes']).splitlines()
               if line.startswith('Microsoft.NETCore.App 10.')]
    if len(runtime) != 1:
        raise ValueError(f'Cannot resolve a unique .NET 10 runtime: {runtime}')
    raw_version = probe(['dotnet', 'tool', 'list', '--tool-path', str(TOOL.parent)])
    if not any(line.split()[:2] == ['dotnet-stryker', '5.2.0'] for line in raw_version.splitlines()):
        raise ValueError(raw_version)
    versions = {'stryker': '5.2.0', 'sdk': sdk, 'compiler': probe(['dotnet', str(csc), '-version']),
                'runtime': runtime[0], 'runner': 'mtp/xunit.v3/3.2.2'}
    docker = probe(['docker', 'info', '--format', '{{.OSType}} {{.ServerVersion}}'])
    image = probe(['docker', 'image', 'inspect', 'postgres:17-alpine', '--format', '{{.Id}} {{json .RepoDigests}}'])
    docker_dependencies = {'postgres:17-alpine': image}
    raw_ryuk = probe(['docker', 'image', 'ls', 'testcontainers/ryuk', '--no-trunc',
                      '--format', '{{.Repository}}:{{.Tag}} {{.ID}} {{.Digest}}'])
    for row in raw_ryuk.splitlines():
        tag, image_id, digest = row.split()
        docker_dependencies[tag] = f'{image_id} {digest}'
    return {'versions': versions, 'dockerEngine': docker, 'postgresImage': image,
            'imageDependencies': docker_dependencies, 'strykerShim': str(TOOL),
            'strykerShimSha256': literal.digest(TOOL), 'compilerSha256': literal.digest(csc),
            'packageCache': str(CACHE), 'platform': platform.platform(), 'capturedAtUtc': now(),
            'environmentOverrides': {key: value for key, value in environment(Path('/isolated/workspace')).items()
                                     if key in {'UseMicrosoftTestingPlatformRunner', 'NuGetAudit', 'DOTNET_CLI_TELEMETRY_OPTOUT',
                                                'TESTINGPLATFORM_TELEMETRY_OPTOUT', 'CustomAfterMicrosoftCommonTargets', 'NO_COLOR'}}}


def offsets(source, location):
    lines = source.splitlines(keepends=True)
    return tuple(len(''.join(lines[:point['line'] - 1]).encode('utf-16-le')) // 2 + point['column'] - 1
                 for point in (location['start'], location['end']))


def native_candidates(report):
    source_by_file = {}
    candidate_by_id = {}
    for report_path, entry in report['files'].items():
        name = f"Products.Api/{report_path.split('/Products.Api/', 1)[1]}"
        if name not in SCOPE:
            continue
        original = (ROOT / name).read_bytes().decode('utf-8-sig')
        if original != entry['source']:
            raise ValueError(f'Native report source mismatch: {name}')
        source_by_file[name] = original
        for mutant in entry['mutants']:
            start, end = offsets(original, mutant['location'])
            candidate_by_id[mutant['id']] = {
                'file': name, 'location': mutant['location'], 'mutator': mutant['mutatorName'],
                'replacement': mutant['replacement'],
                'original': original.encode('utf-16-le')[2 * start:2 * end].decode('utf-16-le'),
                'sourceSha256': literal.digest(ROOT / name),
            }
    return source_by_file, candidate_by_id


def mutation_patterns(sources, candidates, targets):
    patterns = []
    for file in sorted({candidates[target]['file'] for target in targets}):
        spans = {identifier: offsets(sources[file], item['location']) for identifier, item in candidates.items() if item['file'] == file}
        included = {span for identifier, span in spans.items() if identifier in targets}
        excluded = {span for identifier, span in spans.items() if identifier not in targets
                    and any(a <= span[0] and span[1] <= b for a, b in included)}
        survivors = {identifier for identifier, (x, y) in spans.items()
                     if any(a <= x and y <= b for a, b in included) and not any(a <= x and y <= b for a, b in excluded)}
        expected = set(targets).intersection(spans)
        if survivors != expected:
            raise ValueError(f'Unexpected recovery selection retention in {file}: {survivors} instead of {expected}')
        name = f"**/Products/{Path(file).name}"
        patterns.extend(f'{name}{{{start}..{end}}}' for start, end in sorted(included))
        patterns.extend(f'!{name}{{{start}..{end}}}' for start, end in sorted(excluded))
    return patterns


def retain_unselected_file_reports(patterns, selected_files, source_inputs):
    """Keep generated rows in JSON while matching no real mutation outside the selection."""
    for path in source_inputs:
        if path.startswith('Products.Api/') and path.endswith('.cs') and path not in selected_files:
            length = len((ROOT / path).read_bytes().decode('utf-8-sig').encode('utf-16-le')) // 2
            file = path.removeprefix('Products.Api/')
            patterns.append(f'**/{file}{{{length + 1}..{length + 2}}}')
    return patterns


def campaign_args(name):
    return [str(TOOL), '--config-file', f'{REL}/{name}.stryker.json',
            '--output', f'.prod03-native-output/{name}', '--skip-version-check',
            '--break-on-initial-test-failure', '--log-to-file']


def prepare():
    source_snapshot = literal.read_json(SOURCE_SNAPSHOT)
    literal.verify_inputs(ROOT, source_snapshot['inputs'])
    versions = installed_versions()
    literal.write_json(OUTPUT / 'execution-environment.json', versions)
    historical_report = literal.read_json(HISTORICAL)
    sources, candidates = native_candidates(historical_report)
    if len(candidates) != 111:
        raise ValueError(f'Expected 111 historical scoped candidates, got {len(candidates)}')
    literal.write_json(OUTPUT / 'historical-candidates.json', candidates)
    critical = [{'id': obligation, **{key: candidates[reference][key] for key in ('file', 'mutator', 'replacement', 'location')},
                 'acceptedKillingTests': [f'ProductUpdateTests.{method}']}
                for obligation, (reference, _, method) in CRITICAL.items()]
    crosswalk = {
        'requirements': {obligation: {'historicalCandidate': reference, 'detectionObligation': detector, 'test': f'ProductUpdateTests.{method}'}
                         for obligation, (reference, detector, method) in CRITICAL.items()},
        'controlledObligations': {'UPD-MUT-AUTH': project_path(OFFICIAL / 'controlled-auth-plan.json')},
        'scopeRationale': 'The historical four production files retain all applicable native operators in Standard mode. The full GREEN suite runs generated tests separately. The selected mutation suite has independent HTTP, test-server parsing, durable PostgreSQL, and scheduling assertions.',
        'boundedProgress': 'Candidate 136 has a structurally non-advancing loop on nonempty input. Candidate 136 remains in the denominator. The historical framework watchdog supplied no attributable completed assertion.',
        'historicalReportSha256': literal.digest(HISTORICAL),
        'historicalNativeTestCount': 14,
    }
    literal.write_json(OUTPUT / 'critical-crosswalk.json', crosswalk)
    configurations = {'primary': [f'**/Products/{Path(file).name}' for file in SCOPE]}
    configurations |= {group: mutation_patterns(sources, candidates, targets) for group, targets in GROUPS.items()}
    for name, patterns in configurations.items():
        selection = SCOPE if name == 'primary' else {candidates[i]['file'] for i in GROUPS[name]}
        retain_unselected_file_reports(patterns, selection, source_snapshot['inputs'])
        literal.write_json(OUTPUT / f'{name}.stryker.json', {'stryker-config': CONFIG | {'mutate': patterns}})
    dependency_inputs = exact_inputs([*source_snapshot['inputs'], SIDECAR, f'{REL}/test-assembly-identity.targets',
                                      f'{REL}/execution-environment.json'])
    literal.write_json(OUTPUT / 'recovery-environment.json', {'schemaVersion': 1, 'platform': 'linux-x64', 'dependencyInputs': dependency_inputs})
    context = FEATURE / 'resolved/feature-context.json'
    context_inputs = literal.read_json(context)['inputs']
    literal.verify_inputs(ROOT, context_inputs)
    inputs = exact_inputs([*dependency_inputs, *context_inputs, project_path(context), project_path(FEATURE / 'resolved/requirements.json'),
                           project_path(SOURCE_SNAPSHOT), project_path(OFFICIAL / 'controlled-auth-plan.json'),
                           f'{REL}/recovery-environment.json', f'{REL}/critical-crosswalk.json',
                           f'{REL}/historical-candidates.json', f'{REL}/run-native.py',
                           *(f'{REL}/{name}.stryker.json' for name in configurations)])
    literal.write_json(OUTPUT / 'campaign-snapshot.json', {'schemaVersion': 1, 'baseRevision': source_snapshot['baseRevision'], 'inputs': inputs})
    # The PowerShell plan writer binds canonical candidate digests and admitted GREEN evidence.
    literal.write_json(OUTPUT / 'plan-draft.json', {'schemaVersion': 1, 'acceptanceScope': 'PROD-03', 'productionScope': SCOPE,
        'riskProfile': 'critical', 'inputs': exact_inputs([*inputs, f'{REL}/campaign-snapshot.json']), 'greenEvidence': f'{REL}/green.json',
        'greenGateId': 'REQUIRED-TESTS', 'recoveryEnvironment': f'{REL}/recovery-environment.json', 'criticalObligations': critical,
        'campaigns': [{'id': name, 'kind': 'acceptance' if name == 'primary' else 'recovery',
                       'scope': SCOPE if name == 'primary' else sorted({candidates[i]['file'] for i in GROUPS[name]}),
                       'testProjects': [TEST_PROJECT], 'testSources': TEST_SOURCES, 'testBoundary': 'HTTP and migrated local PostgreSQL 17',
                       'configuration': f'{REL}/{name}.stryker.json', 'productionRoot': 'Products.Api', 'coverageAnalysis': 'perTest',
                       'runner': 'mtp', 'toolVersion': '5.2.0', 'parallelism': 4, 'budgetSeconds': 1800 if name == 'primary' else 600,
                       'command': shlex.join(campaign_args(name))} for name in configurations],
        'recoveryCandidateIds': GROUPS})
    print(f'Frozen {len(inputs)} inputs and selected {sum(map(len, GROUPS.values()))} historical recovery targets.')


def run(name):
    if name == 'pilot':
        budget = 180
    else:
        plan_path = OUTPUT / 'plan.json'
        plan = literal.read_json(plan_path)
        ready = literal.read_json(OUTPUT / 'plan-validation.json')
        if ready['status'] != 'ready' or ready['planSha256'] != literal.digest(plan_path):
            raise ValueError('Official plan is absent or not admitted')
        literal.verify_inputs(ROOT, plan['inputs'])
        campaign = next(item for item in plan['campaigns'] if item['id'] == name)
        if shlex.join(campaign_args(name)) != campaign['command']:
            raise ValueError('Native command differs from the frozen campaign')
        budget = campaign['budgetSeconds']
    snapshot = literal.read_json(OUTPUT / 'campaign-snapshot.json')['inputs']
    compiled = OUTPUT / 'linux-workspace.txt'
    if name == 'pilot':
        if compiled.exists():
            raise ValueError('Primary workspace already created')
        workspace = Path(tempfile.mkdtemp(prefix='prod03-official-native-')) / 'snapshot'
        literal.copy_snapshot(ROOT, workspace, snapshot)
        compiled.write_text(str(workspace) + '\n')
    else:
        workspace = Path(compiled.read_text().strip())
        literal.verify_inputs(workspace, snapshot)
    native_cwd = workspace / 'Products.Api.Tests'
    env = environment(workspace)
    destination = OUTPUT / name
    destination.mkdir()
    if name == 'pilot':
        baseline = ['dotnet', 'build', TEST_PROJECT, '--configuration', 'Release', '--source', str(CACHE)]
        method = 'ProductUpdateTests.Given_development_openapi_When_read_Then_put_declares_api_key_and_condition'
        test = ['dotnet', 'run', '--project', TEST_PROJECT, '--configuration', 'Release', '--no-build', '--no-restore', '--',
                '--filter-method', method, '--report-xunit-trx', '--report-xunit-trx-filename', 'green.trx',
                '--results-directory', '.prod03-green']
        green = {}
        for stage, argv in (('build', baseline), ('test', test)):
            log_path = destination / f'green-{stage}.log'
            start = perf_counter()
            with log_path.open('xb') as log:
                result = subprocess.run(argv, cwd=workspace, env=env, stdout=log, stderr=subprocess.STDOUT,
                                        timeout=120, check=False)
            green[stage] = {'command': shlex.join(argv), 'exitCode': result.returncode, 'logPath': project_path(log_path),
                            'elapsedSeconds': round(perf_counter() - start, 3)}
            result.check_returncode()
        green['trxPath'] = project_path(destination / 'green.trx')
        shutil.copyfile(workspace / '.prod03-green/green.trx', ROOT / green['trxPath'])
        literal.write_json(destination / 'green-observed.json', green)
        sources, candidates = native_candidates(literal.read_json(HISTORICAL))
        targets = ('86', '124', '125')
        patterns = mutation_patterns(sources, candidates, targets)
        retain_unselected_file_reports(patterns, {candidates[i]['file'] for i in targets}, snapshot)
        literal.write_json(workspace / REL / 'pilot.stryker.json', {'stryker-config': CONFIG | {'mutate': patterns}})
        shutil.copyfile(workspace / REL / 'pilot.stryker.json', destination / 'selected.stryker.json')
    # Stryker discovers the referenced production project from the dedicated test directory.
    # The CLI consumes the same canonical filename and exact pinned configuration bytes from that directory.
    config = f'{REL}/{name}.stryker.json'
    projected_config = native_cwd / config
    projected_config.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(workspace / config, projected_config)
    if literal.digest(projected_config) != literal.digest(workspace / config):
        raise ValueError('Projected native configuration bytes differ from the frozen source')
    started = now()
    begin = perf_counter()
    code = None
    with (destination / 'console.log').open('xb') as log:
        try:
            process = subprocess.Popen(campaign_args(name), cwd=native_cwd, env=env, start_new_session=True,
                                       stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT)
            code = process.wait(timeout=budget)
        except subprocess.TimeoutExpired:
            literal.stop_process_tree(process)
            code = process.wait(timeout=10)
    duration = perf_counter() - begin
    run_directory = native_cwd / '.prod03-native-output' / name
    report = run_directory / 'reports/mutation-report.json'
    if report.is_file():
        shutil.copyfile(report, destination / 'report.json')
    native_log = run_directory / 'logs/stryker-log.txt'
    if native_log.is_file():
        shutil.copyfile(native_log, destination / 'stryker.log')
    literal.verify_inputs(workspace, snapshot)
    identity = workspace / 'Products.Api.Tests/bin/Release/net10.0/Products.Api.Tests.uniqueid'
    if not identity.is_file() or literal.digest(identity) != snapshot[SIDECAR]:
        raise ValueError('The native build did not copy the pinned xUnit assembly identity')
    literal.write_json(destination / 'observed.json', {'startedAtUtc': started, 'finishedAtUtc': now(),
        'elapsedSeconds': round(duration, 3), 'exitCode': code, 'workspace': str(workspace), 'command': shlex.join(campaign_args(name)),
        'workingDirectory': str(native_cwd), 'configurationSha256': literal.digest(projected_config),
        'sidecarSha256': literal.digest(identity)})
    return code


if __name__ == '__main__':
    command = sys.argv[1]
    if command == 'prepare':
        prepare()
    elif command == 'prepare-pilot':
        prepare()
        sys.exit(run('pilot'))
    elif command in ('pilot', 'primary', *GROUPS):
        sys.exit(run(command))
    else:
        raise ValueError(f'Unsupported command: {command}')
