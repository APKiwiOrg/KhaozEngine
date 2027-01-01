#!/usr/bin/env python3
"""Exercise the product inventory and replay tracked paths with the pinned shared matcher."""
import argparse
from collections import Counter
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor
from contextlib import redirect_stderr
from copy import deepcopy
from functools import cache
from graphlib import TopologicalSorter
from hashlib import sha256
import importlib.util
import io
import json
import multiprocessing
import os
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
import textwrap
import xml.etree.ElementTree as ET
from unittest.mock import patch

from packed_gpu_gate_workflows import Context, Document, FUNCTIONS, execute, status_checked

ROOT = Path(__file__).resolve().parents[2]
RIDS = ('linux-x64', 'linux-arm64', 'osx-arm64', 'win-x64')
NATIVE_BUILDS = {f'native-build-{rid}' for rid in RIDS}
NATIVE_MANAGED = {f'native-managed-{rid}' for rid in RIDS}
MAC_MANAGED_OUTPUT = 'native-managed-mac-test-output'
# Only a library run has these, and native-object-workflow.test.py holds its roster.
LIBRARY_ONLY = {f'native-object-bytes-{rid}' for rid in ('linux-x64', 'linux-arm64', 'osx-arm64')}


def load_module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


def load_matcher(path):
    sys.path.insert(0, str(path.parent.parent / 'lib'))
    sys.path.insert(0, str(path.parent))
    return load_module('ci_scope', path)


@cache
def planner():
    """The planner and its one reading of the repository, because a run of its own opens every project file again."""
    module = load_module('ci_product_build', ROOT / 'scripts/ci-product-build.py')
    return module, module.read_repository()


@cache
def head_commit():
    return subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()


def planned(arguments, environment=os.environ, repository=None):
    module, checkout = planner()
    parser = module.argument_parser()
    parser.prog = 'ci-product-build.py'
    try:
        options = parser.parse_args(arguments)
    except SystemExit as refusal:
        raise AssertionError(f'The planner does not take these arguments: {arguments}') from refusal
    with patch.dict(os.environ, environment):
        result = module.plan(options, repository or checkout)
    return json.loads(json.dumps(result))


def planned_by_command(arguments):
    command = [sys.executable, '-B', 'scripts/ci-product-build.py', *arguments]
    result = subprocess.run(command, cwd=ROOT, text=True, capture_output=True)
    assert result.returncode == 0, result.stderr
    return json.loads(result.stdout)


def plan(full, segments, directory, native_base=None, run=planned):
    options = [] if native_base is None else ['--native-base', native_base, '--include-candidate-gate']
    return run([str(full).lower(), json.dumps(segments), '--solutions', str(directory), *options])


# Hands the step's own planner arguments to this process and gives the step the answer.
ANSWERED_PLANNER = '''python3() {
  if [[ "$1 $2" != '-B scripts/ci-product-build.py' ]]; then command python3 "$@"; return; fi
  printf '%s\\0' "${@:3}" >> "$FIXTURE_PLANNER/arguments"
  cat "$FIXTURE_PLANNER/plan" 2> /dev/null
}
'''


def run_step(script, environment):
    """Run a workflow step up to its planner call, plan with the arguments it gave, then run it with that plan."""
    with tempfile.TemporaryDirectory() as directory:
        command = ['bash', '-e', '-c', ANSWERED_PLANNER + script]
        options = {'cwd': ROOT, 'env': {**environment, 'FIXTURE_PLANNER': directory}, 'capture_output': True, 'text': True}
        stopped = subprocess.run(command, **options)
        asked = Path(directory) / 'arguments'
        assert stopped.returncode and asked.is_file(), f'The step must stop when it gets no plan: {stopped.stderr}'
        arguments = asked.read_text()
        asked.unlink()
        answer = planned(arguments.split('\0')[:-1], environment)
        (Path(directory) / 'plan').write_text(json.dumps(answer))
        output = subprocess.run(command, check=True, **options).stdout
        assert asked.read_text() == arguments, 'The step must ask for one plan, because every call gets the same answer'
        return output


def check_solution_destination_alias(scratch):
    destination = scratch / 'physical' / 'solutions'
    destination.mkdir(parents=True)
    alias = scratch / 'linked-solutions'
    try:
        alias.symlink_to(destination, target_is_directory=True)
    except OSError:
        if os.name == 'nt':
            return
        raise

    selected = plan(False, ['game'], alias)
    assert sorted(projects(alias / 'product.slnx')) == selected['build_roots']


def check_gui_theme_stage(scratch):
    gui = 'KhaozEngine.Gui.Tests/KhaozEngine.Gui.Tests.csproj'
    discovery = runpy.run_path(str(ROOT / 'scripts/world_data_projects.py'))
    assert discovery['test_projects']([ROOT / gui], render=True) == [ROOT / gui]
    assets = scratch / 'gui-assets.json'
    assets.write_text(json.dumps({'project': {'restore': {'projectPath': str(ROOT / gui)}}, 'libraries': {}}))
    assert discovery['restored_test_domains'](assets) == ['render']

    module, repository = planner()
    assert gui in module.registered_native_projects(repository.graph)
    args = ['false', '["gui"]', '--include-candidate-gate']
    gui_plan = planned(args)
    assert gui_plan['native'] and gui_plan['windows_stage']
    assert gui_plan['native_test_rids'] == ['linux-x64']
    assert gui in gui_plan['windows_test_roots']
    assert gui in gui_plan['test_roots']
    parts = gui_plan['test_part_roots']
    part = next(number for number, roots in enumerate(parts, 1) if gui in roots)
    test = planned([*args, '--test-part', f'{part}/{len(parts)}'])
    assert gui in test['test_roots'] and test['native_test_rids'] == ['linux-x64']
    assert not test['world_data_tests'], test


def check_test_stage_routing(matcher, rules, scratch):
    check_gui_theme_stage(scratch)
    for path in (
        'native/src/physics/shapes/shape_store.hpp',
        'native/src/abi/abi_version.cpp',
        'native/include/khaoz/khaoz_core.h',
        'native/include/khaoz/khaoz_abi_version.h',
    ):
        full, segments, _ = matcher.select(rules, [path])
        assert not full
        assert {'physics-jolt', 'server', 'map-doc-physics', 'floating-point',
                'tile-world-physics-floating-point'} <= set(segments), (path, segments)

    full, segments, _ = matcher.select(rules, ['KhaozEngine.WorldMap/Source.cs'])
    assert not full and 'physics' not in segments
    plan_work = scratch / 'solutions'
    linux = plan(False, ['physics-jolt'], plan_work)
    adapter = 'KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj'
    assert adapter in linux['test_roots']
    retained = plan(False, ['render'], plan_work, head_commit())
    assert not retained['native'] and adapter in retained['test_roots'], retained
    water = plan(False, ['water-kernel'], plan_work)
    assert linux['physics_rids'] == ['linux-x64']
    assert water['physics_rids'] == ['linux-x64']
    foundation = plan(False, ['foundation'], plan_work)
    assert foundation['physics_rids'] == foundation['native_test_rids'] == []
    assert water['native_test_rids'] == ['linux-arm64', 'linux-x64']
    for segment in ('map-doc', 'compile-items-benchmark'):
        world_data = plan(False, [segment], plan_work)
        assert world_data['world_data_tests'] == world_data['build_roots']
        assert world_data['physics_rids'] == []
        assert world_data['native_test_rids'] == ['linux-x64']
    assert plan(False, ['compile-map-doc-oracle-harness'], plan_work)['native_test_rids'] == ['linux-x64']
    for part in ([], ['--test-part', '1/1']):
        floating_point = planned(['false', '["floating-point"]', '--include-candidate-gate', *part])
        assert floating_point['physics_rids'] == []
        assert floating_point['world_data_tests'] == ['KhaozEngine.FloatingPoint.Tests/KhaozEngine.FloatingPoint.Tests.csproj']
        assert floating_point['native_test_rids'] == ['linux-x64']
    render_alone = plan(False, ['compile-coverage-verify-tests'], plan_work)
    assert render_alone['physics_rids'] == render_alone['world_data_tests'] == []
    assert render_alone['native_test_rids'] == ['linux-x64']

    fake = scratch / 'physics-resolver'
    fake.write_text(
        '#!/bin/sh\n'
        'case "$*" in\n'
        '    "--host --allow-reused-objects --rid linux-x64"|'
        '"--host --allow-reused-objects --rid osx-arm64"|'
        '"--host --allow-reused-objects --rid win-x64"|'
        '"--host --allow-reused-objects --rid linux-arm64 --world-data"|'
        '"--host --allow-reused-objects --rid linux-x64 --world-data") ;;\n'
        '    "--host --allow-reused-objects --rid win-x64 --physics-qualification "*) printf "{}\\n" > "$6" ;;\n'
        '    *) exit 2 ;;\n'
        'esac\n'
        'if [ "$FIXTURE_RETAINED" = no ]; then exit 22; fi\n'
        'printf "%s\\n" "$FIXTURE_STAGE/lib/$4"\n'
    )
    fake.chmod(0o755)
    stage = scratch / 'verified-stage'
    (stage / 'lib/linux-x64').mkdir(parents=True)
    for rid in ('linux-arm64', 'osx-arm64', 'win-x64'):
        (stage / 'lib' / rid).mkdir()
    (stage / 'inventory.json').touch()
    for route, rid, stage_plan, available in (
        ('retained-physics', 'linux-x64', retained, 'yes'),
        ('missing-world-data', 'linux-x64', world_data, 'no'),
        ('retained-world-data', 'linux-x64', world_data, 'yes'),
        ('retained-arm64', 'linux-arm64', {**foundation, 'native_test_rids': ['linux-arm64']}, 'yes'),
        ('missing-arm64', 'linux-arm64', {**foundation, 'native_test_rids': ['linux-arm64']}, 'no'),
        ('retained-pr', 'win-x64', {**foundation, 'pr_physics_rids': ['win-x64']}, 'yes'),
    ):
        destination = scratch / route
        result = subprocess.run(
            ['bash', 'scripts/ci-product-physics-stage.sh', str(destination)],
            input=json.dumps(stage_plan), text=True, capture_output=True, cwd=ROOT,
            env={**os.environ, 'KE_NATIVE_STAGE_RESOLVER': str(fake),
                 'FIXTURE_STAGE': str(stage), 'FIXTURE_RETAINED': available},
        )
        assert result.returncode == 0, result.stderr
        routed = json.loads(result.stdout)
        assert routed['native'] == (available == 'no')
        assert routed['test_roots'] == stage_plan['test_roots']
        assert (destination / rid / 'inventory.json').is_file() == (available == 'yes')
        assert (destination / 'qualification' / f'{rid}.json').is_file() == (rid == 'win-x64')
    candidate = {**foundation, 'candidate': True}
    for retained in ('yes', 'no'):
        destination = scratch / f'candidate-retained-{retained}'
        result = subprocess.run(
            ['bash', 'scripts/ci-product-physics-stage.sh', str(destination)],
            input=json.dumps(candidate), text=True, capture_output=True, cwd=ROOT,
            env={**os.environ, 'KE_NATIVE_STAGE_RESOLVER': str(fake),
                 'FIXTURE_STAGE': str(stage), 'FIXTURE_RETAINED': retained},
        )
        assert result.returncode == 0, result.stderr
        assert json.loads(result.stdout)['native'] == (retained == 'no')
        found = {path.parent.name for path in destination.glob('*/inventory.json')}
        assert found == ({'linux-x64', 'osx-arm64'} if retained == 'yes' else set())

    module, _ = planner()
    event = scratch / 'tooling-pr.json'
    event.write_text('{"action":"synchronize","pull_request":{"labels":[]}}')
    head = head_commit()
    for suite, changed, expected in (
        ('renderer', 'tools/Renderer.Perf.Tooling.Tests/Fixture.cs', {'linux-x64', 'osx-arm64', 'win-x64'}),
        ('coverage', 'tools/Coverage.Verify.Tests/Fixture.cs', {'linux-x64'}),
        ('items', 'tools/Items.Benchmark.Tests/Fixture.cs', {'linux-x64'}),
    ):
        with patch.object(module, 'changed_paths', return_value=[changed]):
            tooling = planned(['false', '[]', '--native-base', head, '--pr-event-file', str(event)])
        assert tooling['pr_tooling_suites'] == [suite] and not tooling['pr_physics_rids'], tooling
        destination = scratch / f'tooling-{suite}'
        result = subprocess.run(
            ['bash', 'scripts/ci-product-physics-stage.sh', str(destination)],
            input=json.dumps(tooling), text=True, capture_output=True, cwd=ROOT,
            env={**os.environ, 'KE_NATIVE_STAGE_RESOLVER': str(fake),
                 'FIXTURE_STAGE': str(stage), 'FIXTURE_RETAINED': 'yes'},
        )
        assert result.returncode == 0, result.stderr
        assert {path.parent.name for path in destination.glob('*/inventory.json')} == expected, suite
        assert not (destination / 'qualification').exists(), suite
        if suite == 'items':
            event.write_text('{"action":"unlabeled","label":{"name":"ci/product-only"},"pull_request":{"labels":[]}}')
            with patch.object(module, 'changed_paths', return_value=[changed]):
                released = planned(['false', '[]', '--native-base', head, '--pr-event-file', str(event)])
            assert released['pr_tooling_suites'] == ['items'] and released['pr_tooling_rids'] == ['linux-x64'], released
        if suite == 'renderer':
            reducer = runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))['group_reuse']
            reduced = reducer(tooling, dict(routes=['tooling'], url='', attempt=1, tree=head))
            assert not reduced['pr_tooling_rids'] and not reduced['pr_physics_rids'], reduced

    check_tooling_stage_handoff(scratch)
    check_vulkan_candidate_stage_handoff(scratch)


def check_tooling_stage_handoff(scratch):
    local_action = '.github/actions/physics-test-stage/action.yml'
    native_loader = 'KhaozEngine.Render3D/Models/NativeGltfDocument.cs'
    current = {file for file in (local_action, native_loader) if (ROOT / file).is_file()}
    workflow_dir = ROOT / '.github/workflows'
    workflows = {}
    cases = (
        ('tooling-validation', 'renderer', 'macOS', 'osx-arm64', ('Build',), 'render'),
        ('tooling-validation', 'renderer', 'Windows', 'win-x64', ('Build',), 'render'),
        ('tooling-validation', 'renderer', 'Linux', 'linux-x64', ('Build',), 'render'),
        ('tooling-validation', 'coverage', 'Linux', 'linux-x64', ('Build',), 'render'),
        ('tooling-validation', 'items', 'Linux', 'linux-x64', ('Build',), 'physics'),
        ('foliage-conformance', 'conformance', 'Linux', '', ('Build',), 'host-build'),
        ('windows-console', 'native-console', 'Windows', '', ('Build: managed tests',), 'host-build'),
        ('gpu-hosted-bench', 'bench', 'Linux', '', ('Build (Linux)', 'Build (Windows)'), 'ordinary'),
        ('gpu-hosted-bench', 'renderer-bench', 'Linux', '', ('Build isolated renderer performance project',), 'isolated'),
    )
    action_path = ROOT / local_action
    action = Document(action_path.name, action_path.read_text()).read()
    resolver = next(step for step in action['runs']['steps'] if step.get('id') == 'resolve')
    (scratch / 'scripts').mkdir()
    (scratch / 'scripts/resolve-native-stage.py').write_text(textwrap.dedent('''        import json, os, sys
        from pathlib import Path
        Path('resolver.json').write_text(json.dumps([sys.argv[1:], os.environ.get('KHAOZ_NATIVE_STAGE')]))
        print(Path.cwd() / 'selected/lib')
    '''))

    for filename, job, runner_os, rid, builds, mode in cases:
        if filename not in workflows:
            path = workflow_dir / f'{filename}.yml'
            workflows[filename] = Document(path.name, path.read_text()).read()['jobs']
        steps = workflows[filename][job]['steps']
        stage_index, = (index for index, step in enumerate(steps)
                        if step.get('uses', '').endswith('/physics-test-stage'))
        for build in builds:
            build_index, = (index for index, step in enumerate(steps) if step.get('name') == build)
            assert stage_index < build_index, (job, build)
        stage = steps[stage_index]
        sources = ('', 'hosted', 'current', 'retained', 'unavailable') if filename == 'tooling-validation' else ('',)
        for source in sources:
            run = ScopedRun({'inputs.pr-stage-source': source, 'runner.os': runner_os,
                             'github.workspace': str(scratch)})
            for files, enabled in ((current, True),
                                   ({local_action}, mode not in ('render', 'isolated')),
                                   (set(), mode not in ('render', 'isolated', 'physics'))):
                with patch.dict(FUNCTIONS, hashFiles=lambda path: 'present' if path in files else ''):
                    assert run.holds(run.condition(stage.get('if', True))) is enabled, (job, source, files)
            inputs = {key: item.get('default', '') for key, item in action['inputs'].items()}
            inputs.update(run.value(stage.get('with', {})))
            temp = scratch / 'runner'
            context = {f'inputs.{key}': value for key, value in inputs.items()}
            context.update({'runner.temp': str(temp), 'github.token': ''})
            arguments = ['--host', '--allow-reused-objects']
            if mode == 'isolated':
                arguments.extend(['--checkout', str(scratch)])
            if rid:
                arguments.extend(['--rid', rid])
            downloaded = str(temp / 'physics-test-stage')
            if source == 'current':
                arguments.extend(['--same-run-stage', downloaded])
            arguments.append('--world-data')
            if mode != 'physics':
                arguments.append('--render')
            if mode == 'host-build' or (not source and filename == 'tooling-validation'):
                arguments.append('--allow-ci-build')
            check_stage_resolver(scratch, resolver, context, source, arguments, downloaded)


def check_stage_resolver(scratch, resolver, context, source, arguments, downloaded):
    recording = scratch / 'resolver.json'
    recording.unlink(missing_ok=True)
    exports = scratch / 'stage-env'
    exports.write_text('')
    run = ScopedRun(context)
    stage_env = {key: run.text(value) for key, value in resolver['env'].items()}
    environment = {**os.environ, **stage_env,
                   'RUNNER_OS': 'Linux', 'GITHUB_ENV': str(exports), 'GITHUB_OUTPUT': str(scratch / 'outputs'),
                   'GITHUB_ACTION_PATH': str(scratch / '.github/actions/physics-test-stage')}
    Path(environment['GITHUB_ACTION_PATH']).mkdir(parents=True, exist_ok=True)
    result = subprocess.run(['bash', '-c', resolver['run']], cwd=scratch, capture_output=True, text=True,
                            env=environment)
    assert result.returncode == (22 if source == 'unavailable' else 0), (arguments, result)
    if source == 'unavailable':
        assert not recording.exists() and not exports.read_text()
    else:
        expected_stage = {'retained': downloaded, 'current': None}.get(source, '')
        assert json.loads(recording.read_text()) == [arguments, expected_stage], (arguments, result)
        assert exports.read_text().splitlines() == [
            f'KhaozNativeLibPath={scratch.resolve() / "selected/lib"}', 'KhaozNativeLibraryOnly=true'], (source, exports.read_text())


def check_vulkan_candidate_stage_handoff(scratch):
    workflow = ROOT / '.github/workflows/cross-platform-gpu.yml'
    steps = Document(workflow.name, workflow.read_text()).read()['jobs']['gpu-golden']['steps']
    download_index, = (i for i, step in enumerate(steps) if step.get('id') == 'vulkan-build-candidate')
    select_index, = (i for i, step in enumerate(steps)
                     if step.get('name') == 'Select the verified Vulkan candidate for the build')
    build_index, = (i for i, step in enumerate(steps) if step.get('name') == 'Build the shard in Release')
    probe_index, = (i for i, step in enumerate(steps) if step.get('uses') == './.github/actions/vulkan-suite-setup')
    assert download_index < select_index < build_index < probe_index

    download, select, probe = steps[download_index], steps[select_index], steps[probe_index]
    action = ROOT / '.github/actions/vulkan-suite-setup/action.yml'
    downloads = [step for step in Document(action.name, action.read_text()).read()['runs']['steps']
                 if step.get('uses', '').startswith('actions/download-artifact@')]
    existing, = downloads
    assert download['with'] == existing['with']
    for native, evidence, provider, runner, expected in (
        (True, True, 'candidate', 'Linux', True),
        (False, True, 'candidate', 'Linux', False),
        (True, False, 'candidate', 'Linux', False),
        (True, True, 'control', 'Linux', False),
        (True, True, 'candidate', 'Windows', False),
    ):
        run = ScopedRun({'matrix.nativeRenderer': native, 'matrix.vulkanEvidence': evidence,
                         'matrix.provider': provider, 'runner.os': runner,
                         'steps.vulkan-build-candidate.outcome': 'success' if expected else 'skipped'})
        assert run.holds(run.condition(download['if'])) is expected
        assert run.holds(run.condition(select['if'])) is expected
        downloaded = run.text(probe['with']['candidate-downloaded'])
        composite = ScopedRun({'inputs.provider': provider, 'inputs.candidate-downloaded': downloaded})
        assert composite.holds(composite.condition(existing['if'])) is (provider == 'candidate' and not expected)

    library = scratch / 'vulkan-suite-native/libkhaoz_native.so'
    library.parent.mkdir()
    library.write_bytes(b'provider image')
    digest = sha256(library.read_bytes()).hexdigest()
    exports = scratch / 'vulkan-stage-env'
    for given, expected in ((digest, True), ('0' * len(digest), False)):
        exports.write_text('')
        run = ScopedRun({'needs.vulkan-stage.outputs.digest': given})
        selected = subprocess.run(
            ['bash', '-c', select['run']], cwd=scratch, capture_output=True, text=True,
            env={**os.environ, **run.value(select['env']), 'RUNNER_TEMP': str(scratch), 'GITHUB_ENV': str(exports)},
        )
        assert (selected.returncode == 0) is expected, selected
        expected_env = [f'KhaozNativeLibPath={library.parent}', 'KhaozNativeLibraryOnly=true'] if expected else []
        assert exports.read_text().splitlines() == expected_env


def check_pr_physics_routes():
    route_path = ROOT / 'scripts/ci_product_pr_routes.py'
    assert route_path.is_file(), 'Product Scope needs a PR route planner'
    routes = runpy.run_path(str(route_path))
    select = routes['select']
    needs_windows_window_life = routes['needs_windows_window_life']
    for path in ('KhaozEngine.Windowing/AppWindow.cs', 'KhaozEngine.Platform/PlatformWindow.cs',
                 'KhaozEngine.Gpu.Vulkan/Internal/Cpp/CppGpuDevice.Presentation.cs',
                 'KhaozEngine.Render.Tests/Windowing/AppWindowLifeReplays.cs'):
        assert needs_windows_window_life([path]), path
    assert not needs_windows_window_life(['KhaozEngine.Render.Tests/Gpu/DrawTests.cs'])
    nav_path = 'KhaozEngine.Movement/PhysicsNavBake.cs'
    items_path = 'tools/Items.Benchmark.Tests/ItemsBenchmarkAcceptanceTests.cs'
    for kind, labels, removed, full, segments, paths, expected in (
        ('synchronize', [], '', False, ['render'], [], {'gpu'}),
        ('synchronize', [], '', False, ['tile-world-physics'], [], {'terrain'}),
        ('synchronize', [], '', False, [], [nav_path], {'nav'}),
        ('synchronize', [], '', False, [], [items_path], {'tooling'}),
        ('synchronize', [], '', True, [], [], {'gpu', 'terrain', 'nav', 'tooling'}),
        ('synchronize', [], '', True, [], None, {'gpu', 'terrain', 'nav', 'tooling'}),
        ('synchronize', ['ci/product-only'], '', True, [], None, set()),
        ('synchronize', ['ci/gpu-by-dispatch'], '', True, [], [], {'terrain'}),
        ('synchronize', ['ci/gpu-by-dispatch'], '', True, [], None, {'terrain', 'nav', 'tooling'}),
        ('unlabeled', [], 'ci/gpu-by-dispatch', True, [], None, {'gpu'}),
        ('unlabeled', [], 'ci/product-only', True, [], None, {'gpu', 'terrain', 'nav', 'tooling'}),
        ('unlabeled', ['ci/gpu-by-dispatch'], 'ci/product-only', True, [], None,
         {'terrain', 'nav', 'tooling'}),
        ('unlabeled', [], 'unrelated', True, [], None, set()),
    ):
        selected, suites = select(full, segments, paths, kind, labels, removed)
        assert {name for name, reason in selected.items() if reason == 'selected'} == expected, selected
        assert ('nav' in suites) == ('nav' in expected), suites
        assert bool(set(suites) - {'nav'}) == ('tooling' in expected), suites

    with tempfile.TemporaryDirectory() as directory:
        event = Path(directory) / 'pr.json'
        head = head_commit()
        for kind, labels, full, expected in (
            ('synchronize', [], True, True),
            ('synchronize', ['unrelated'], True, True),
            ('synchronize', ['ci/product-only'], True, False),
            ('synchronize', ['ci/gpu-by-dispatch'], True, False),
            ('unlabeled', [], True, False),
            ('synchronize', [], False, False),
            ('checks_requested', [], True, True),
        ):
            event_name = 'merge_group' if kind == 'checks_requested' else 'pull_request'
            payload = ({'merge_group': {'base_sha': head, 'head_sha': head}} if event_name == 'merge_group'
                       else {'pull_request': {'labels': [{'name': label} for label in labels]}})
            event.write_text(json.dumps({'action': kind, 'label': {'name': 'ci/product-only'}, **payload}))
            plan = planned([str(full).lower(), '[]', '--native-base', head, '--scope-event', event_name,
                            '--pr-event-file', str(event)])
            assert plan['pr_full'] == expected and bool(plan['pr_full_skips']) == expected, (kind, labels, plan)
            if expected:
                skip = routes['UNSHARDED_SUITE_SKIP']
                assert f'GPU / {skip}' in plan['pr_full_skips']
                assert (f'GPU Metal / {skip}' in plan['pr_full_skips']) == (event_name == 'pull_request')

    for workflow in ('desktop-packed-qualification.yml', 'gpu-packed-cell.yml', 'showcase-packed-win-x64.yml',
                     'vulkan-headless-qualification.yml', 'windows-packed-vulkan-goldens.yml'):
        body = (ROOT / '.github/workflows' / workflow).read_text()
        assert 'workflow_call:' in body and 'workflow_dispatch:' not in body, workflow
    cell = (ROOT / '.github/workflows/gpu-packed-cell.yml').read_text()
    measure = cell.partition("      - name: 'Package: measure the JIT and NativeAOT publishes'\n")[2].split('\n      - ', 1)[0]
    assert 'run-packed-gpu-sizes.py publish' in measure

    desktop = (ROOT / '.github/workflows/desktop-packed-qualification.yml').read_text()
    jobs = dict(re.findall(r'^  ([\w-]+):\n(.*?)(?=^  [\w-]+:\n|\Z)', desktop, re.M | re.S))
    required = {'desktop-feed', *(f'gpu-packed-{rid}' for rid in ('linux-x64', 'linux-arm64', 'osx-arm64', 'win-x64'))}
    def needs(job):
        return {name.strip() for name in re.search(r'needs:\s*\[(.*?)\]', jobs[job], re.S)[1].split(',')}

    assert needs('desktop-sizes') == required
    assert re.search(r'^    runs-on: ubuntu-(?:latest|\d+\.\d+)$', jobs['desktop-sizes'], re.M)
    assert '--local-rid' not in jobs['desktop-sizes']
    for token in ('pattern: desktop-publish-sizes-*', '--output "$RUNNER_TEMP/desktop-sizes.json"',
                  '${{ runner.temp }}/desktop-sizes.json'):
        assert token in jobs['desktop-sizes'], token
    assert 'desktop-sizes' in needs('verdict')
    assert 'gpu-packed-refusals' in needs('verdict')
    assert needs('gpu-packed-refusals') == {'desktop-feed'}
    for token in ('rid: [linux-x64, win-x64]', 'Test: isolated packed startup refusals',
                  'export KE_PACKED_LAVAPIPE_FILES=', 'dpkg-query -L mesa-vulkan-drivers:amd64 > "$KE_PACKED_LAVAPIPE_FILES"',
                  'native/probes/window-system/run-linux.py x11 --', 'xauth xvfb',
                  '--refusals "$KE_PACKED_MANIFEST"', 'gpu-packed-refusals-${{ matrix.rid }}'):
        assert token in jobs['gpu-packed-refusals']


def check_physics_load_attestation(scratch):
    path = ROOT / 'scripts/native_physics_attestation.py'
    assert path.is_file(), 'A native physics load receipt verifier is required'
    with patch.object(sys, 'path', [str(path.parent), *sys.path]):
        verify = runpy.run_path(str(path))['verify_load']
    host = scratch / 'test-host'
    loaded = host / 'runtimes/linux-x64/native/libkhaoz_native.so'
    loaded.parent.mkdir(parents=True)
    loaded.write_bytes(b'the actual native image')
    producer = {'repository': 'APKiwiOrg/KhaozEngine', 'workflow': 'product-ci.yml',
                'run': 42, 'attempt': 2, 'job': 100, 'artifact': 201, 'archive_sha256': 'c' * 64}
    digest = sha256(loaded.read_bytes()).hexdigest()
    receipt = {'rid': 'linux-x64', 'sha256': digest, 'abi': 1, 'producer': producer}
    observation = {'rid': 'linux-x64', 'sha256': digest, 'abi': 1, 'path': str(loaded)}
    assert not verify(receipt, observation, host, expected_run=42)
    for proof, expected_run, reason in (
        (observation, 43, 'NATIVE_PRODUCER_MISMATCH'),
        ({**observation, 'rid': 'win-x64'}, 42, 'NATIVE_RID_MISMATCH'),
        ({**observation, 'sha256': 'b' * 64}, 42, 'NATIVE_DIGEST_MISMATCH'),
        ({**observation, 'abi': 2}, 42, 'NATIVE_ABI_MISMATCH'),
        ({**observation, 'path': str(host / loaded.name)}, 42, 'NATIVE_LOADED_PATH_MISMATCH'),
        (None, 42, 'NATIVE_LOAD_PROOF_MISSING'),
    ):
        assert verify(receipt, proof, host, expected_run=expected_run) == [reason], (proof, expected_run)
    receipt_path = scratch / 'qualification.json'
    observation_path = scratch / 'observation.json'
    observation_path.write_text(json.dumps(observation))
    for attempt, recovered_from, expected in (('1', 'current', 1), ('2', 'current', 0), ('2', 'retained', 1)):
        receipt_path.write_text(json.dumps({**receipt, 'recovered_from': recovered_from}))
        env = dict(os.environ, KE_PHYSICS_STAGE_SOURCE='current', GITHUB_RUN_ID='43', GITHUB_RUN_ATTEMPT=attempt)
        result = subprocess.run([sys.executable, '-B', str(path), str(receipt_path), '--observation',
                                 str(observation_path), '--test-host', str(host)],
                                env=env, capture_output=True, text=True, check=False)
        assert result.returncode == expected, result.stderr
    loaded.write_bytes(b'a replacement native image')
    assert verify(receipt, observation, host, expected_run=42) == ['NATIVE_DIGEST_MISMATCH']


def check_bench_physics_staging(workflow, graph):
    action = 'uses: ./.github/actions/physics-test-stage'
    staged = []
    for name, body in re.findall(r'^  ([\w-]+):\n(.*?)(?=^  [\w-]+:\n|\Z)', workflow, re.M | re.S):
        test_calls = re.finditer(r'\bdotnet test ([\w./-]+\.csproj)\b', body)
        for call in test_calls:
            project = call[1]
            if project in graph and graph[project] & {
                'KhaozEngine.Physics.Jolt/KhaozEngine.Physics.Jolt.csproj',
            }:
                assert action in body[:call.start()], (name, project)
                staged.append(name)
    assert staged, 'Expected a GPU bench job with a physics-dependent test project'


def check_registered_native_roots(scratch):
    module, repository = planner()
    registry = scratch / "native/ci/managed-tests.txt"
    registry.parent.mkdir(parents=True)
    registry.write_text((ROOT / "native/ci/managed-tests.txt").read_text()
                        + "KhaozEngine.Foundation.Tests/KhaozEngine.Foundation.Tests.csproj\n")
    repository = repository._replace(native_projects=module.registered_native_projects(repository.graph, scratch))

    for segment, expected in (("foundation", True), ("world-map", False)):
        actual = planned(["false", json.dumps([segment]), "--include-candidate-gate"], repository=repository)
        assert actual["native"] == expected, (segment, actual)
        render = "KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
        assert (render in actual["build_roots"]) == expected
        assert render not in actual["test_roots"]


def projects(path):
    return [(path.parent / item.attrib['Path']).resolve().relative_to(ROOT).as_posix()
            for item in ET.parse(path).iter('Project')]


def check_resolver_checkout_history():
    consumers = re.compile(r'uses: \./[^\n]*physics-test-stage\b|scripts/(?:resolve-native-stage\.py|ci-product-physics-stage\.sh)\b')
    problems = []
    for name in ('ci', 'cross-platform-gpu', 'gpu-vulkan-sync', 'terrain-format', 'physics-rebase-perf',
                 'tooling-validation', 'gpu-hosted-bench', 'product-ci', 'foliage-conformance',
                 'cpp-vulkan-prepare'):
        workflow = (ROOT / f'.github/workflows/{name}.yml').read_text().split('\njobs:\n', 1)[1]
        assert consumers.search(workflow), name
        for job, body in re.findall(r'^  ([\w-]+):\n(.*?)(?=^  [\w-]+:\n|\Z)', workflow, re.M | re.S):
            steps = re.split(r'(?=^      - )', body, flags=re.M)
            for index, step in enumerate(steps):
                if not consumers.search(step):
                    continue
                checkout = next((previous for previous in reversed(steps[:index])
                                 if 'uses: actions/checkout@' in previous
                                 and not re.search(r'^          path:', previous, re.M)), '')
                required = ('fetch-depth: 0', 'filter: blob:none')
                if not all(re.search(rf'^          {re.escape(setting)}\s*$', checkout, re.M) for setting in required):
                    problems.append(f'{name}.yml {job} must give the resolver full blobless checkout history')
                break
    assert not problems, '\n'.join(problems)


def check_tooling_and_census_routes(matcher, rules):
    legacy = (ROOT / '.github/workflows/ci.yml').read_text()
    legacy = legacy.split('      - name: Repo convention checks', 1)[1].split(
        '      - uses: actions/setup-dotnet', 1)[0]
    command = re.compile(r'^          ((?:sh|python3) scripts/tests/\S+\.test\.(?:sh|py))$', re.M)
    expected = command.findall(legacy)
    assert len(expected) == 20, 'Expected twenty legacy tooling registrations'
    workflow = (ROOT / '.github/workflows/product-ci.yml').read_text()
    stage = workflow.partition("      - name: 'Test: tooling'\n")[2].split('\n      - ', 1)[0]
    roster = (ROOT / 'scripts/tests/tooling-tests.txt').read_text()
    roster = re.sub(r' # (?:serial|slow)(?: (?:serial|slow))*\n', '\n', roster)
    assert 'run: python3 -B scripts/run-script-tests.py --all --jobs 4\n' in stage
    problems = []
    action = (ROOT / '.github/actions/native-ci-scope/action.yml').read_text()
    pin = re.search(r'/ci-scope@([0-9a-f]{40})', action)[1]
    assert f'ref: {pin}\n          path: obj/ci-workflows' in workflow
    assert 'python3 -B scripts/tests/ci-product-build.test.py --matcher obj/ci-workflows/' in roster
    assert 'python3 -B scripts/tests/packed-gpu-sizes.test.py' in roster
    assert 'python3 -B scripts/tests/packed-gpu-gate.test.py' in roster
    assert 'python3 -B scripts/tests/packed-gpu-gate-roster.test.py' in roster
    assert 'python3 -B scripts/tests/check-required-test-names.test.py' in roster
    check = 'python3 -B scripts/check_conventions.py'
    conventions = workflow.partition("      - name: 'Test: conventions'\n")[2].split('\n      - ', 1)[0]
    assert check in conventions and check in legacy
    assert 'python3 -B scripts/tests/check-required-test-names.test.py' in legacy
    if command.findall(textwrap.indent(roster, '          ')) != expected:
        problems.append('Test: tooling must execute the twenty legacy fixture commands in order')

    for path in (
        'scripts/ci-prior-gate.sh', 'scripts/hooks/file-change-guard.pl', '.githooks/pre-push',
        '.claude/settings.json', '.codex/hooks.json', 'AGENTS.md', 'CLAUDE.md',
        *(path.relative_to(ROOT).as_posix() for path in (ROOT / '.github/workflows').glob('*.yml')),
        'KhaozEngine.Showcase/KhaozEngine.Showcase.csproj',
        'KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj', 'test-shared/AllocationMeasurement.props',
        'scripts/packed-showcase/ShowcaseQualification.cs', 'scripts/run-packed-gpu-showcase.py',
        'scripts/packed_gpu_showcase_build.py', 'scripts/packed_gpu_showcase_receipt.py',
        'scripts/tests/packed-gpu-showcase.test.py',
        'scripts/PackedGoldenTestIdentity.cs', 'scripts/run-packed-gpu-goldens.py',
        'scripts/tests/packed-gpu-goldens.test.py',
        'scripts/packed_gpu_sizes.py', 'scripts/run-packed-gpu-sizes.py', 'scripts/packed-gpu-sizes.schema.json',
        'scripts/packed_gpu_refusals.py', 'scripts/packed_gpu_startup.py', 'scripts/tests/packed_gpu_gate_cells.py',
        'scripts/tests/packed_gpu_gate_cocoa.py', 'scripts/tests/packed_gpu_gate_campaign.py',
        'scripts/tests/packed_gpu_gate_samples.py',
        'scripts/packed_gpu_gate.py', 'scripts/packed_gpu_gate_host.py', 'scripts/packed_gpu_gate_routes.py',
        'scripts/packed_gpu_gate_physical.py', 'scripts/packed_gpu_gate_suites.py', 'scripts/packed_gpu_gate_distribution.py',
        'scripts/run-packed-gpu-gate.py', 'scripts/tests/packed-gpu-gate.test.py',
        'scripts/tests/packed-gpu-sizes.test.py',
        'scripts/tests/packed-gpu-gate-roster.test.py', 'scripts/tests/packed_gpu_gate_workflows.py',
        'scripts/gpu-test-shards.py', 'scripts/ci_product_pr_routes.py', 'scripts/ci-product-build.py',
        'scripts/run-script-tests.py', 'scripts/tests/tooling-tests.txt',
        '.github/workflows/linux-check.yml', 'scripts/linux-check.py', 'scripts/tests/linux-check.test.py',
        'scripts/ci-product-physics-stage.sh', 'native/ci/build-recipe.json', 'native/scripts/native_build_recipe.py',
    ):
        full, segments, _ = matcher.select(rules, [path])
        if not (full or 'tooling' in segments):
            problems.append(f'{path} must select the tooling fixtures')

    for path in (
        'scripts/pack-packages.sh', 'scripts/pack-local-feed.sh', 'scripts/pack-standard.sh',
        'scripts/tag-standard.sh', 'scripts/resolve-native-stage.py', 'scripts/tests/pack-stage-fixture.py',
        'build/WaterPrismCensus.props', 'build/WaterPrismCensus.targets',
        'scripts/regenerate-water-prism-census.py', 'scripts/check-water-kernel-trx.py',
        'KhaozEngine.TileWorld.Physics.Tests/Fixtures/WaterPrismCensusBaseline.json',
    ):
        full, segments, _ = matcher.select(rules, [path])
        if not (full or 'water-kernel' in segments):
            problems.append(f'{path} must select the census and water proof')
    assert not problems, '\n'.join(problems)


def product_scope_plan(decision, event, before, checkout=None, tested='false', *, linux_event=None):
    workflow = (ROOT / '.github/workflows/product-ci.yml').read_text()
    step = workflow.split('      - name: Resolve build and test roots\n', 1)[1].split('\n      - ', 1)[0]
    assign = textwrap.dedent(step.split('        run: |\n', 1)[1]).split('\necho "$SCOPE_REASON"', 1)[0]
    env = {
        **os.environ, 'FULL': str(decision.full).lower(), 'SEGMENTS': json.dumps(decision.segments),
        'SCOPE_REASON': decision.reason, 'SCOPE_EVENT': event, 'BASE_SHA': before, 'TESTED': tested,
    }
    if checkout is not None:
        env.update(GIT_DIR=str(checkout / '.git'), GIT_WORK_TREE=str(checkout))
    env['LINUX_ONLY'] = 'false'
    if linux_event is not None:
        env.update(LINUX_ONLY='true', GITHUB_EVENT_PATH=str(linux_event))
    return json.loads(run_step(assign + '\nprintf "%s\n" "$plan"', env))


def check_candidate_native_plans(matcher, rules, scratch):
    proof = 'KhaozEngine.Render.Tests/Gpu/TexturedGoldenVulkanRun.cs'
    head = head_commit()
    failures = []
    for label, paths in (
        ('workflow-only full run', ['.github/workflows/product-ci.yml']),
        ('render plus native loader test', [proof, 'KhaozEngine.Native.Tests/NativeLoaderTests.cs']),
    ):
        full, tokens, _ = matcher.select(rules, paths)
        result = plan(full, tokens, scratch, head)
        if not result['native'] or not result['candidate']:
            failures.append(f'{label} lost native validation')

    checkout = scratch / 'failed-push'
    checkout.mkdir()

    def git(*args, **options):
        return subprocess.check_output(['git', '-C', str(checkout), *args], text=True, **options)

    def move_to(commit):
        git('update-ref', '--no-deref', 'HEAD', commit)

    git('init', '-q')
    git('fast-import', '--quiet', input=''.join(
        f'commit refs/heads/history\ncommitter Fixture <fixture@example.test> {index} +0000\n'
        f'data {len(contents)}\n{contents}\nM 100644 inline {path}\ndata {len(contents)}\n{contents}\n'
        for index, (path, contents) in enumerate((
            ('native/fixture.txt', 'passing native inputs'),
            ('native/fixture.txt', 'unvalidated native inputs'),
            (proof, 'render proof change'),
            ('KhaozEngine.Render.Tests/Render2D/ImageDecodeProcess.cs', 'native image test change'),
            ('tools/NavCapture.Research.Tests/Fixture.cs', 'untested navigation tooling'),
            ('README.md', 'unaffected prose'),
        ))))
    passing, before, current, image, nav, prose = git('rev-list', '--reverse', 'refs/heads/history').split()
    move_to(current)
    repo = 'owner/engine'
    path = '.github/workflows/product-ci.yml'
    workflow = matcher.Workflow(repo, path, 'main', 'current')
    history = []
    for index, (sha, outcome) in enumerate(((passing, 'success'), (before, 'failure')), 1):
        stamp = f'2026-01-01T00:0{index}:00Z'
        history.append({'event': 'push', 'conclusion': outcome, 'head_sha': sha, 'id': index,
                        'created_at': stamp, 'updated_at': stamp, 'path': path,
                        'repository': {'full_name': repo}, 'head_repository': {'full_name': repo}})

    def run_git(args):
        result = subprocess.run(['git', '-C', str(checkout), *args], capture_output=True)
        return result.returncode, result.stdout

    decision = matcher.decide('push', {'before': before}, 'branch', (ROOT / '.github/ci-scope.txt').read_text(),
                              current, run_git, lambda _: {'workflow_runs': history}, workflow)
    assert not decision.full and {'render', 'compile-native'} <= set(decision.segments), decision
    result = product_scope_plan(decision, 'push', before, checkout)
    if not result['native'] or not result['candidate']:
        failures.append('main push after a failed native change reused unvalidated native inputs')

    isolated_scene = decision._replace(segments=['render'])
    if not product_scope_plan(isolated_scene, 'push', before, checkout)['native']:
        failures.append('the scene-only planner did not use the scope action baseline')

    history[-1]['conclusion'] = 'success'
    new_base = matcher.decide('push', {'before': before}, 'branch', (ROOT / '.github/ci-scope.txt').read_text(),
                              current, run_git, lambda _: {'workflow_runs': history}, workflow)
    assert not new_base.full and new_base.segments == ['render'], new_base
    result = product_scope_plan(new_base, 'push', before, checkout)
    assert result['candidate'] and not result['native'], result
    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/1910
    assert {name for name, selected in result.get('pr_routes', {}).items() if selected} == {'gpu'}, result

    check_linux_branch_scope(matcher, checkout, scratch, before, current)

    queue_run = {**history[-1], 'event': 'merge_group', 'head_sha': current, 'id': 3}

    def fetch_queue(endpoint):
        return {'workflow_runs': [queue_run] if 'event=merge_group' in endpoint else history}

    queue_workflow = workflow._replace(base_events=('push', 'merge_group'))
    queue_scope = matcher.decide('push', {'before': before}, 'branch', (ROOT / '.github/ci-scope.txt').read_text(),
                                 current, run_git, fetch_queue, queue_workflow)
    assert not queue_scope.full and not queue_scope.segments and queue_scope.changed == 0, queue_scope
    reused = product_scope_plan(queue_scope, 'push', before, checkout)
    assert reused['reuse'] and not any(reused['pr_routes'].values()) and not reused['pr_physics_rids'], queue_scope
    full = product_scope_plan(new_base._replace(full=True), 'push', before, checkout)
    assert full['pr_full'] and full['pr_routes'] == dict.fromkeys(('gpu', 'terrain', 'nav', 'tooling'), True)
    reused = product_scope_plan(new_base._replace(full=True), 'push', before, checkout, tested='true')
    assert reused['reuse'] and not any(reused['pr_routes'].values()) and not reused['pr_physics_rids']

    move_to(image)
    image_scope = matcher.decide('push', {'before': current}, 'branch', (ROOT / '.github/ci-scope.txt').read_text(),
                                 image, run_git, lambda _: {'workflow_runs': history}, workflow)
    assert not image_scope.full and image_scope.segments == ['render'], image_scope
    result = product_scope_plan(image_scope, 'push', current, checkout)
    assert result['candidate'] and result['native'], result

    move_to(prose)
    nav_scope = matcher.decide('push', {'before': nav}, 'branch', (ROOT / '.github/ci-scope.txt').read_text(),
                               prose, run_git, lambda _: {'workflow_runs': history}, workflow)
    result = product_scope_plan(nav_scope, 'push', nav, checkout)
    assert result['pr_tooling_suites'] == ['nav'] and result['pr_routes']['gpu'], result
    assert not failures, '\n'.join(failures)


def workflow_job(workflow, job):
    return workflow.split(f'\n  {job}:\n', 1)[1].split('\n\n  ', 1)[0]


def check_carried_skips(finish, needs, scratch):
    """A reused group or unrelated label removal accepts every needed skip but Scope and the extras, new jobs too."""
    step = finish.split('        id: carried-skips\n', 1)[1].split('\n      - ', 1)[0]
    script = step.split('        run: ', 1)[1]
    gate = ' '.join(step.split('        if: >-\n', 1)[1].split('\n        env:', 1)[0].split())
    allow = finish.split('          allow-skipped: >-\n', 1)[1].split('\n          allow-skipped-always:', 1)[0]
    grouped_branch = "needs.scope.outputs.group-reuse == 'true' && steps.carried-skips.outputs.jobs ||"
    released = re.search(r"(\(github\.event\.action == 'unlabeled' && [^)]*\)) &&\s+steps\.carried-skips\.outputs\.jobs", allow)
    assert grouped_branch in allow and released, allow
    assert gate == f"needs.scope.outputs.group-reuse == 'true' || {released.group(1)}", gate
    required = re.search(r"REQUIRED: \$\{\{ needs\.scope\.outputs\.group-reuse == 'true' && "
                         r"format\('scope \{0\}', needs\.scope\.outputs\.group-reuse-required\) \|\| '' \}\}", step)
    assert required, step
    results = {job: {'result': 'skipped', 'outputs': {}} for job in (*needs, 'native-added-later')}
    results['scope']['result'] = 'success'

    def carried(required_jobs):
        output = Path(tempfile.mkdtemp(dir=scratch)) / 'output'
        env = {**os.environ, 'NEEDS': json.dumps(results), 'REQUIRED': required_jobs, 'GITHUB_OUTPUT': str(output)}
        subprocess.run(['bash', '-e', '-c', script], env=env, check=True)
        return output.read_text().strip().removeprefix('jobs=').split()

    jobs = {*needs, 'native-added-later'}
    assert set(carried('scope test-secrets gpu-pr-metal')) == jobs - {'scope', 'test-secrets', 'gpu-pr-metal'}
    assert set(carried('scope test-secrets')) == jobs - {'scope', 'test-secrets'}
    assert set(carried('')) == jobs


def check_secret_scan():
    workflow = (ROOT / '.github/workflows/product-ci.yml').read_text()
    scan = workflow_job(workflow, 'test-secrets')
    # Scope and the scan share eligibility, including label removals that carry a prior verdict.
    scope_if = re.search(r'^    if: (.*)$', workflow_job(workflow, 'scope'), re.M).group(1)
    assert re.findall(r'^    if: (.*)$', scan, re.M) == [scope_if], scan
    assert not re.search(r'^    needs:', scan, re.M), scan
    assert re.search(r'^    runs-on: ubuntu-26\.04$', scan, re.M), scan
    assert re.search(r'^    timeout-minutes: 20$', scan, re.M), scan
    assert re.search(r'^    permissions:\n      contents: read\n    steps:', scan, re.M), scan
    assert re.search(r'^      - uses: actions/checkout@[0-9a-f]{40} .*\n'
                     r'        with:\n          fetch-depth: 0\n          persist-credentials: false$', scan, re.M), scan
    assert re.search(r'^      - uses: APKiwiOrg/ci-workflows/\.github/actions/ci-secret-scan@[0-9a-f]{40} ', scan, re.M), scan

    finish = workflow_job(workflow, 'ci-passed')
    needs = re.search(r'^    needs: \[(.*)\]$', finish, re.M).group(1).split(', ')
    assert 'test-secrets' in needs, needs
    skip_policy = finish.split('          allow-skipped:', 1)[1].split('          full:', 1)[0]
    assert 'test-secrets' not in skip_policy and 'Test: secrets' not in skip_policy, skip_policy


class ScopedRun(Context):
    def __init__(self, values):
        self.values = values

    def lookup(self, *path):
        return self.values.get('.'.join(path))

    def runs(self, job):
        needed = job.get('needs', [])
        if isinstance(needed, str):
            needed = [needed]
        condition = self.condition(job.get('if', True))
        return self.holds(condition) and (status_checked(condition) or all(
            self.lookup('needs', name, 'result') == 'success' for name in needed))

    def with_results(self, jobs, results):
        needs = {name: [job['needs']] if isinstance(job.get('needs'), str) else job.get('needs', [])
                 for name, job in jobs.items()}
        for name in TopologicalSorter(needs).static_order():
            if name not in results:
                results[name] = 'success' if self.runs(jobs[name]) else 'skipped'
            self.values[f'needs.{name}.result'] = results[name]
        return results


def check_linux_branch_scope(matcher, checkout, scratch, base, head):
    workflow = (ROOT / '.github/workflows/product-ci.yml').read_text()
    scope = Document('product-ci.yml', workflow).read()['jobs']['scope']
    step = {item['id']: item for item in scope['steps'] if 'id' in item}
    match_checkout = next(item['with'] for item in scope['steps']
                          if item.get('with', {}).get('repository') == 'APKiwiOrg/ci-workflows')
    assert step['scope']['uses'].endswith(f"@{match_checkout['ref']}")
    matcher_path = Path(matcher.__file__)
    shared = checkout / match_checkout['path']
    shared.parent.mkdir(parents=True)
    shared.symlink_to(matcher_path.parents[3], target_is_directory=True)
    (checkout / '.github').mkdir()
    (checkout / '.github/ci-scope.txt').write_text((ROOT / '.github/ci-scope.txt').read_text())
    subprocess.run(['git', 'update-ref', 'refs/remotes/origin/main', base], cwd=checkout, check=True)
    output = scratch / 'linux-scope-output'
    event = scratch / 'dispatch.json'
    event.write_text(json.dumps({'ref': 'feature/render'}))
    subprocess.run(['bash', '-eo', 'pipefail', '-c', step['linux-scope']['run']], cwd=checkout, check=True,
                   env={**os.environ, 'GITHUB_EVENT_NAME': 'workflow_dispatch', 'GITHUB_EVENT_PATH': str(event),
                        'GITHUB_REF_TYPE': 'branch', 'GITHUB_SHA': head, 'GITHUB_OUTPUT': str(output),
                        'RUNNER_TEMP': str(scratch)}, capture_output=True, text=True)
    values = dict(line.split('=', 1) for line in output.read_text().splitlines())
    assert values['base'] == base and values['full'] == 'false' and json.loads(values['segments']) == ['render'], values

    run = ScopedRun({'inputs.linux-only': True, 'github.event_name': 'workflow_dispatch',
                     **{f'steps.linux-scope.outputs.{key}': value for key, value in values.items()}})
    env = {key: run.text(step['plan']['env'][key]) for key in ('FULL', 'SEGMENTS', 'SCOPE_REASON', 'SCOPE_EVENT', 'BASE_SHA')}
    decision = argparse.Namespace(full=env['FULL'] == 'true', segments=json.loads(env['SEGMENTS']), reason=env['SCOPE_REASON'])
    result = product_scope_plan(decision, env['SCOPE_EVENT'], env['BASE_SHA'], checkout, linux_event=event)
    assert result['candidate'] and not result['native'] and not result['pr_routes'], result


def check_host_compiler_scope(host):
    changed, = [step for step in host['steps'] if step.get('id') == 'changed']
    assert host['steps'][-1]['if'] == "steps.changed.outputs.native == 'true'"
    with tempfile.TemporaryDirectory() as directory:
        checkout, output = Path(directory) / 'checkout', Path(directory) / 'output'
        git = ['git', '-C', str(checkout), '-c', 'user.name=test', '-c', 'user.email=test@example.invalid', '-c', 'core.hooksPath=/dev/null']
        subprocess.run(['git', 'init', '-q', str(checkout)], check=True)
        subprocess.run([*git, 'commit', '-q', '--allow-empty', '-m', 'main'], check=True)
        subprocess.run([*git, 'update-ref', 'refs/remotes/origin/main', 'HEAD'], check=True)
        for path, native in (('docs/notes.txt', 'false'), ('native/tests/test_map.cpp', 'false'), ('native/README.md', 'false'),
                             ('native/src/map.cpp', 'true')):
            (checkout / path).parent.mkdir(parents=True, exist_ok=True)
            (checkout / path).write_text('changed\n')
            subprocess.run([*git, 'add', path], check=True)
            subprocess.run([*git, 'commit', '-q', '-m', path], check=True)
            output.write_text('')
            subprocess.run(['bash', '-e', '-c', changed['run']], cwd=checkout, check=True, capture_output=True,
                           env={**os.environ, 'GITHUB_OUTPUT': str(output)})
            assert output.read_text() == f'native={native}\n', (path, output.read_text())


def check_linux_check_jobs():
    wrapper_path = ROOT / '.github/workflows/linux-check.yml'
    wrapper = Document(wrapper_path.name, wrapper_path.read_text()).read()
    assert set(wrapper['on']) == {'workflow_dispatch'}
    dispatch_input = wrapper['on']['workflow_dispatch']['inputs']['tooling-only']
    assert dispatch_input['type'] == 'boolean' and dispatch_input['default'] is False
    assert wrapper['concurrency']['cancel-in-progress'] is True
    assert set(wrapper['jobs']) == {'check', 'host-compiler', 'windows-scope', 'windows-native',
                                    'windows-native-worlddata', 'windows-output', 'windows-tests'}
    caller = wrapper['jobs']['check']
    assert caller['uses'] == './.github/workflows/product-ci.yml'
    foliage = Document('foliage-conformance.yml', (ROOT / '.github/workflows/foliage-conformance.yml').read_text()).read()
    host, conformance = wrapper['jobs']['host-compiler'], foliage['jobs']['conformance']
    assert host['runs-on'] in conformance['strategy']['matrix']['runner']
    stage, = [step['with'] for step in conformance['steps'] if step.get('uses') == './.github/actions/physics-test-stage']
    assert stage['world-data'] == stage['render'] == stage['allow-host-build'] == 'true'
    check_host_compiler_scope(host)
    for mode, only, stage, expected in (
        ('off', False, '', {'check', 'host-compiler'}),
        ('off', True, '', {'check'}),
        ('native', False, '', {'windows-native', 'windows-native-worlddata'}),
        ('managed', False, 'retained', {'windows-scope', 'windows-output', 'windows-tests'}),
        ('managed', False, 'current', {'windows-scope', 'windows-native', 'windows-output', 'windows-tests'}),
    ):
        run = ScopedRun({
            'inputs.windows': mode, 'inputs.tooling-only': only,
            'needs.windows-scope.result': 'success' if mode == 'managed' else 'skipped',
            'needs.windows-scope.outputs.parts': '[1]' if mode == 'managed' else '[]',
            'needs.windows-scope.outputs.stage': stage,
            'needs.windows-native.result': 'success' if stage == 'current' else 'skipped',
            'needs.windows-output.result': 'success' if mode == 'managed' else 'skipped',
        })
        starts = {name for name, job in wrapper['jobs'].items() if run.runs(job)}
        assert starts == expected, (mode, only, starts)
        if mode != 'off':
            assert all(wrapper['jobs'][name]['runs-on'] in ('ubuntu-26.04', 'windows-2025') for name in starts)
    build = host['steps'][-1]['run']
    assert "'-DKHAOZ_NATIVE_DOMAINS=gpu;physics;render;worlddata'" in build
    presets = json.loads((ROOT / 'native/CMakePresets.json').read_text())['buildPresets']
    assert '--build --preset linux-x64 ' in build and {'name': 'base', 'hidden': True, 'nativeToolOptions': ['-k', '0']} in presets
    workflow = Document('product-ci.yml', (ROOT / '.github/workflows/product-ci.yml').read_text()).read()
    inputs = workflow['on']['workflow_call']['inputs']
    assert inputs['linux-only']['type'] == 'boolean'
    assert inputs['tooling-only']['type'] == 'boolean' and inputs['tooling-only']['default'] is False
    assert 'tooling-only' not in workflow['on']['workflow_dispatch']['inputs']
    jobs = workflow['jobs']
    for branch, product in (('windows-native', 'native-build-win-x64'),
                             ('windows-native-worlddata', 'native-worlddata')):
        shared = './.github/actions/native-windows-test'
        assert any(step.get('uses') == shared for step in wrapper['jobs'][branch]['steps'])
        assert any(step.get('uses') == shared for step in jobs[product]['steps'])
    finish, = [item['with'] for item in jobs['ci-passed']['steps'] if 'allow-skipped' in item.get('with', {})]

    def dispatch(tooling):
        run = ScopedRun({'inputs.tooling-only': tooling, 'inputs.windows': 'off', 'github.ref': 'refs/heads/feature/check'})
        return run.value(caller['with']), run.text(wrapper['concurrency']['group']), run.text(wrapper['run-name'])

    regular, regular_group, regular_title = dispatch(dispatch_input['default'])
    tooling, tooling_group, tooling_title = dispatch(True)
    assert tooling_title != regular_title, 'A run of the tooling job alone must not look like a Linux check'
    assert regular == {'linux-only': True, 'tooling-only': False}
    assert tooling == {'linux-only': True, 'tooling-only': True}
    assert regular_group == 'linux-check-refs/heads/feature/check'
    assert tooling_group != regular_group

    for linux_only in (tooling['linux-only'], False):
        run = ScopedRun({'inputs.linux-only': linux_only, 'inputs.tooling-only': tooling['tooling-only'],
                         'github.event_name': 'workflow_dispatch'})
        results = run.with_results(jobs, {})
        started = {name for name, result in results.items() if result == 'success'}
        assert started == {'tooling'}, started
    recipe, = [step for step in jobs['scope']['steps'] if step.get('id') == 'native-recipe']
    platform_jobs = {'native-pack', 'native-smoke', 'native-smoke-unsupported'} | {
        f'native-{kind}-{rid}' for kind in ('build', 'managed') for rid in ('osx-arm64', 'win-x64')
    } | {
        name for name, job in jobs.items() if job.get('uses') or job.get('runs-on', '').startswith(('macos', 'windows'))
    }
    assert {'native-managed-osx-arm64', 'gpu-pr', 'terrain-pr', 'tooling-pr'} <= platform_jobs

    outputs = dict.fromkeys(('full', 'build', 'water', 'arm64-tests', 'physics', 'native', 'candidate',
                             'pr-gpu', 'pr-terrain', 'pr-nav', 'pr-tooling'), 'true')
    outputs.update(reuse='false', segments='[]', **{'group-reuse': 'false', 'test-parts': '[1,2,3]', 'ready-build': 'true',
                   'pr-tooling-suites': '["renderer","nav","items","coverage","physics-trace"]',
                   'pr-tooling-rids': '["linux-x64","osx-arm64","win-x64"]'})
    for linux_only in (True, None):
        run = ScopedRun({
            'inputs.linux-only': linux_only, 'github.event_name': 'workflow_dispatch',
            **{f'needs.{name}.result': 'success' for name in jobs},
            **{f'needs.scope.outputs.{key}': value for key, value in outputs.items()},
        })
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / 'output'
            env = {key: run.text(value) for key, value in recipe['env'].items()}
            subprocess.run(['bash', '-eo', 'pipefail', '-c', recipe['run']], cwd=ROOT, check=True,
                           env={**os.environ, **env, 'GITHUB_OUTPUT': str(output)})
            values = dict(line.split('=', 1) for line in output.read_text().splitlines())
        for key in ('physics-matrix', *(f'{rid}-matrix' for rid in RIDS)):
            run.values[f'needs.scope.outputs.native-{key}'] = values[key]
        for rid in RIDS:
            entries = json.loads(values[f'{rid}-matrix'])['include']
            assert [row['rid'] for row in entries] == ([] if linux_only and not rid.startswith('linux') else [rid])
        if linux_only:
            for name in platform_jobs:
                if name in NATIVE_BUILDS:
                    run.values[f'needs.{name}.result'] = 'skipped'
        skipped = {name for name, job in jobs.items() if not run.runs(job)}
        metal_builds = {'metal-test-output', 'metal-pr-test-output'}
        assert skipped == (platform_jobs if linux_only else {'terrain-pr-macos', 'base-checks'}) | metal_builds | LIBRARY_ONLY, (
            linux_only, skipped)

        if linux_only:
            for name in set(jobs) - skipped:
                job = jobs[name]
                matrix = run.value(job.get('strategy', {}).get('matrix', {}))
                if job.get('runs-on') == '${{ matrix.runner }}':
                    runners = {row['runner'] for row in matrix['include']}
                    assert runners and all(runner.startswith('ubuntu') for runner in runners), (name, runners)
                else:
                    assert job['runs-on'].startswith('ubuntu'), name
        assert run.value(finish['full']) == ('false' if linux_only else 'true')
        allowed = set(run.value(finish['allow-skipped']).split())
        calls = {name for name, job in jobs.items() if 'uses' in job}
        assert allowed == (platform_jobs - calls if linux_only else set()), allowed
        skippable = calls | LIBRARY_ONLY | metal_builds | {'base-checks'}
        assert set(json.loads(run.value(finish['allow-skipped-always']))) == (
            skippable | {jobs[name]['name'] for name in skippable}
        )


def check_native_gpu_verdict():
    """CI passed requires each native GPU job in exactly the runs whose scope selects it."""
    jobs = Document('product-ci.yml', (ROOT / '.github/workflows/product-ci.yml').read_text()).read()['jobs']
    allow, = [step['with']['allow-skipped'] for step in jobs['ci-passed']['steps'] if 'allow-skipped' in step.get('with', {})]
    sanitized = 'native-gpu-sanitized-linux-x64'
    faults = 'native-gpu-faults-linux-x64'
    output = 'gpu-test-output'
    mac = 'native-managed-osx-arm64'
    every = {output, 'native-gpu-linux-x64', faults, sanitized, mac}
    verify, = [step for step in jobs['ci-passed']['steps'] if step.get('name') == 'Verify renderer fault parts']
    for case, scope, build, required in (
        ('native built', {'candidate', 'native'}, 'success', every),
        ('native build failed', {'candidate', 'native'}, 'failure', every),
        ('managed only', {'candidate'}, 'skipped', every - {faults, sanitized}),
        ('tested tree', {'reuse', 'candidate', 'native'}, 'skipped', set()),
        ('no candidate', set(), 'skipped', set()),
        ('no candidate with a rebuilt stage', {'native'}, 'success', {mac}),
    ):
        run = ScopedRun({
            'github.event_name': 'push', 'needs.scope.result': 'success', 'needs.native-build-linux-x64.result': build,
            'needs.scope.outputs.segments': '[]', 'needs.scope.outputs.pr-tooling-suites': '[]',
            'needs.native-build-osx-arm64.result': build,
            **{f'needs.scope.outputs.{name}': str(name in scope).lower() for name in ('reuse', 'candidate', 'native')},
        })
        for name in (output, MAC_MANAGED_OUTPUT):
            run.values[f'needs.{name}.result'] = 'success' if run.holds(run.condition(jobs[name]['if'])) else 'skipped'
        ran = {job for job in every if run.holds(run.condition(jobs[job]['if']))}
        assert ran == (set() if build == 'failure' else required), (case, ran)
        # A format string one slot short drops the last entry, tooling.
        assert (every | {'tooling'}) - set(run.value(allow).split()) == required, (case, run.value(allow))
    for result in ('success', 'failure', 'cancelled', 'skipped'):
        run = ScopedRun({f'needs.{faults}.result': result})
        assert run.holds(run.condition(verify['if'])) == (result != 'skipped'), result


def check_joined_mac_job():
    """The render packet on Metal shares a Mac with the managed tests, and neither hides the other."""
    jobs = Document('product-ci.yml', (ROOT / '.github/workflows/product-ci.yml').read_text()).read()['jobs']
    job = jobs['native-managed-osx-arm64']
    steps = {step['name']: step for step in job['steps'] if 'name' in step}
    packet, programs, managed, physics = order = [
        'Test: managed native render packet on Metal', 'Test: native Metal renderer programs',
        'Test: managed native', 'Test: native physics']
    assert [name for name in steps if name in order] == order
    for native, candidate, output, managed_output, expected in (
        ('true', 'true', 'success', 'success', set(order)),
        ('true', 'false', 'skipped', 'success', {managed, physics}),
        ('true', 'true', 'failure', 'success', {managed, physics}),
        ('true', 'true', 'success', 'failure', {packet, programs}),
        ('false', 'true', 'success', 'skipped', {packet}),
    ):
        fixtures = 'success' if native == 'true' else 'skipped'
        run = ScopedRun({'needs.scope.outputs.native': native, 'needs.scope.outputs.candidate': candidate,
                         'needs.gpu-test-output.result': output, 'runner.os': 'macOS', 'steps.stage.outcome': 'success',
                         'steps.fixtures.outcome': fixtures, 'steps.windows-vulkan.outcome': 'skipped',
                         'steps.managed-output.outcome': managed_output})
        run.values['env.METAL_PACKET'] = run.text(job['env']['METAL_PACKET'])
        assert {name for name in order if run.holds(run.condition(steps[name]['if']))} == expected, (native, candidate, output)
        stage, = (step for step in job['steps'] if step.get('id') == 'stage')
        run.values['matrix.rid'] = 'osx-arm64'
        assert run.text(stage['with']['name']) == (
            'khaoz-native-stage-osx-arm64' if native == 'true' else 'physics-retained-stage-osx-arm64')
    for name in (managed, physics):
        assert status_checked(run.condition(steps[name]['if'])), f'A red packet must not stop {name}'
    for name in (packet, programs):
        assert not status_checked(run.condition(steps[name]['if'])), name
        assert steps[name]['env']['KE_METAL_TEST_PROVIDER'] == 'candidate' and 'continue-on-error' not in steps[name]
    provider = ScopedRun({'steps.fixtures.outcome': 'success', 'steps.windows-vulkan.outcome': 'failure'})
    assert not provider.holds(provider.condition(steps[managed]['if'])), 'Windows needs its Vulkan provider first'

    build = jobs[MAC_MANAGED_OUTPUT]
    assert build['needs'] == 'scope' and build['runs-on'].startswith('ubuntu-')
    assert [step['with']['plan'] for step in build['steps'] if step.get('uses') == './.github/actions/metal-test-output'] == ['native-managed']
    for native, candidate, source, starts in (
        ('true', 'false', 'success', True), ('true', 'true', 'failure', False),
        ('true', 'true', 'skipped', False), ('false', 'true', 'skipped', True),
    ):
        run = ScopedRun({'needs.scope.result': 'success', 'needs.scope.outputs.reuse': 'false',
                         'needs.scope.outputs.native': native, 'needs.scope.outputs.candidate': candidate,
                         'needs.native-build-osx-arm64.result': 'success' if native == 'true' else 'skipped',
                         'needs.gpu-test-output.result': 'success', f'needs.{MAC_MANAGED_OUTPUT}.result': source})
        assert run.runs(build) == (native == 'true') and run.runs(job) == starts
        if native == 'true':
            run.values['inputs.native-library'] = True
            assert not run.runs(build) and not run.runs(job)


def check_split_job_verdict():
    """CI passed waits for every job, and lets one of the split jobs skip in exactly the runs whose own condition skips it."""
    jobs = Document('product-ci.yml', (ROOT / '.github/workflows/product-ci.yml').read_text()).read()['jobs']
    allow, = [step['with']['allow-skipped'] for step in jobs['ci-passed']['steps'] if 'allow-skipped' in step.get('with', {})]
    assert set(jobs['ci-passed']['needs']) == set(jobs) - {'ci-passed'}
    split = {'linux', 'product-test-output', 'product-tests', 'tooling', 'water-x64', 'water-arm64'}
    native = NATIVE_MANAGED | {'native-physics', 'native-worlddata', MAC_MANAGED_OUTPUT}
    unnamed = [name for name, job in jobs.items() if 'matrix' in job.get('strategy', {}) and '${{ matrix.' not in job['name']]
    assert not unnamed, f'GitHub adds the matrix values to the names of {unnamed}'
    for rid in RIDS:
        managed, build = jobs[f'native-managed-{rid}'], jobs[f'native-build-{rid}']
        shown = ScopedRun({'matrix.rid': rid})
        assert shown.text(managed['name']) == f'Test: native-managed-{rid}'
        assert shown.text(build['name']) == f'Build: native-{rid}'
        assert managed['runs-on'] == build['runs-on']
        assert managed['strategy'] == build['strategy']
        assert set(managed['needs']) == {'scope', f'native-build-{rid}'} | (
            {'gpu-test-output', MAC_MANAGED_OUTPUT} if rid == 'osx-arm64' else set())
        assert managed['steps'] == jobs['native-managed-osx-arm64']['steps']
        assert build['steps'] == jobs['native-build-osx-arm64']['steps']
    results, = (step['with'] for step in build['steps'] if step.get('with', {}).get('name') == 'native-results-${{ matrix.rid }}')
    listings = [line.split()[-1].strip('"') for step in build['steps'] for line in step.get('run', '').splitlines()
                if 'list-shipping-objects.py' in line]
    # The container of the Linux build calls the same folder $build.
    assert listings == ['$build/shipping-objects.txt', '$BUILD_DIR/shipping-objects.txt']
    assert '${{ env.BUILD_DIR }}/shipping-objects.txt' in results['path'].splitlines()
    artifacts = {step['with']['name']: step['with']['retention-days'] for step in build['steps']
                 if step.get('uses', '').startswith('actions/upload-artifact@')}
    assert (artifacts['native-managed-fixtures-${{ matrix.rid }}'] == artifacts['metal-cocoa-test-fixture'] ==
            artifacts['khaoz-native-stage-${{ matrix.rid }}'] == 7)
    for case, action, outputs, build, required in (
        ('every suite', 'synchronize', {'full': 'true', 'water': 'true', 'native': 'true', 'test-parts': '[1,2,3]',
                                        'ready-build': 'true'}, 'success', split | native),
        ('several test parts on a retained stage', 'synchronize', {'test-parts': '[1,2]'}, 'skipped', {'linux', 'product-tests'}),
        ('one test part beside a native build', 'synchronize', {'native': 'true', 'test-parts': '[1]'}, 'success',
         {'linux', 'product-tests'} | native),
        ('the script tests alone', 'synchronize', {'segments': '["tooling"]'}, 'skipped', {'linux', 'tooling'}),
        ('the water tests alone', 'synchronize', {'segments': '["water-kernel"]', 'water': 'true', 'test-parts': '[1]'},
         'skipped', split - {'tooling', 'product-test-output'}),
        ('the movement tests alone', 'synchronize', {'segments': '["movement"]', 'arm64-tests': 'true', 'test-parts': '[1]'},
         'skipped', {'linux', 'product-tests', 'water-arm64'}),
        ('prose', 'synchronize', {}, 'skipped', {'linux'}),
        ('tested tree', 'synchronize', {'reuse': 'true', 'full': 'true', 'water': 'true', 'native': 'true'}, 'skipped', set()),
        ('label removal with a stage miss', 'unlabeled', {'native': 'true', 'ready-build': 'true'}, 'success',
         NATIVE_MANAGED | {'native-worlddata', MAC_MANAGED_OUTPUT}),
        ('label removal with a retained stage', 'unlabeled', {}, 'skipped', set()),
    ):
        outputs = {'reuse': 'false', 'group-reuse': 'false', 'full': 'false', 'segments': '[]', 'water': 'false',
                   'arm64-tests': 'false', 'native': 'false', 'candidate': 'false', 'test-parts': '[]', 'ready-build': 'false',
                   'pr-tooling-suites': '[]', **outputs}
        run = ScopedRun({
            'github.event_name': 'pull_request', 'github.event.action': action, 'github.event.label.name': 'ci/gpu-by-dispatch',
            'needs.scope.result': 'success',
            'needs.product-test-output.result': 'success' if outputs['ready-build'] == 'true' else 'skipped',
            f'needs.{MAC_MANAGED_OUTPUT}.result': build,
            **{f'needs.native-build-{rid}.result': build for rid in RIDS},
            **{f'needs.scope.outputs.{name}': value for name, value in outputs.items()}})
        assert {job for job in split | native if run.holds(run.condition(jobs[job]['if']))} == required, case
        assert (split | native) - set(run.value(allow).split()) == required, (case, run.value(allow))

    physics, = (step for step in jobs['native-managed-osx-arm64']['steps'] if step.get('name') == 'Test: native physics')
    for os, stage, runs in (
        ('macOS', 'success', True), ('macOS', 'failure', False),
        ('Linux', 'success', False), ('Windows', 'success', False),
    ):
        run = ScopedRun({'runner.os': os, 'steps.stage.outcome': stage, 'needs.scope.outputs.native': 'true',
                         'steps.managed-output.outcome': 'success'})
        condition = run.condition(physics['if'])
        assert status_checked(condition)
        assert run.holds(condition) == runs, (os, stage)


def load_finish(matcher, jobs):
    step, = (step for step in jobs['ci-passed']['steps'] if '/ci-finish@' in step.get('uses', ''))
    checkout, = (step for step in jobs['tooling']['steps'] if 'ci-finish' in step.get('with', {}).get('sparse-checkout', ''))
    assert step['uses'].endswith(f"@{checkout['with']['ref']}")
    path = Path(matcher.__file__).resolve().parents[1] / 'ci-finish/finish.py'
    return load_module('ci_finish', path), step['with']


def full_scope_run(event, outputs=None):
    scope = {'full': 'true', 'reuse': 'false', 'group-reuse': 'false', 'native': 'true', 'candidate': 'true',
             'build': 'true', 'water': 'true', 'arm64-tests': 'true', 'physics': 'true', 'segments': '[]', 'test-parts': '[1,2,3]',
             'windows-test-parts': json.dumps(planner()[0].full_windows_test_parts()), 'windows-test-stage': 'current',
             'ready-build': 'true', 'pr-gpu': 'true', 'pr-terrain': 'true', 'pr-nav': 'true', 'pr-tooling': 'true',
             'pr-tooling-suites': '["renderer","nav","items","coverage","physics-trace"]',
             'pr-tooling-rids': '["linux-x64","osx-arm64","win-x64"]',
             'pr-full': 'true', 'pr-full-skips': '[]', **(outputs or {})}
    return ScopedRun({'github.event_name': event, 'needs.scope.result': 'success',
                      **{f'needs.scope.outputs.{key}': value for key, value in scope.items()}})


def check_unbuilt_native_consumers(matcher, jobs):
    finish, gate = load_finish(matcher, jobs)
    dependents = {
        'linux-x64': {'linux', 'product-tests', 'gpu-test-output', 'water-x64', 'native-managed-linux-x64',
                      'native-physics', 'native-gpu-linux-x64', 'native-gpu-faults-linux-x64',
                      'native-gpu-sanitized-linux-x64', 'gpu-pr', 'terrain-pr', 'tooling-pr'},
        'linux-arm64': {'water-arm64', 'native-managed-linux-arm64', 'native-physics'},
        'osx-arm64': {'native-managed-osx-arm64', 'gpu-pr-metal', 'terrain-pr-macos', 'tooling-pr-macos'},
        'win-x64': {'windows-tests', 'native-managed-win-x64', 'native-physics', 'gpu-pr', 'terrain-pr', 'tooling-pr'},
    }
    downstream = {'native-pack', 'native-smoke', 'native-smoke-unsupported'}
    for rid, direct_and_indirect in dependents.items():
        failed_build = f'native-build-{rid}'
        for full in ('false', 'true'):
            routes = {'pr-full': full, 'pr-gpu': 'false' if full == 'false' and rid == 'osx-arm64' else 'true'}
            baseline = full_scope_run('merge_group', routes).with_results(jobs, {})
            assert {name for name in NATIVE_BUILDS if baseline[name] == 'success'} == NATIVE_BUILDS
            selected = {name for name in direct_and_indirect | downstream if baseline[name] == 'success'}
            assert selected - downstream == direct_and_indirect - (
                {'gpu-pr-metal'} if routes['pr-gpu'] == 'false' else {'terrain-pr-macos'})
            for failure in ('failure', 'cancelled'):
                run = full_scope_run('merge_group', routes)
                needs = run.with_results(jobs, {failed_build: failure})
                skipped = {name for name in jobs if baseline[name] == 'success' and needs[name] == 'skipped'}
                assert skipped == selected, (rid, failure, full, skipped ^ selected)
                allowed = finish.parse_allowed(run.text(gate['allow-skipped']))
                always = finish.parse_allowed(run.text(gate['allow-skipped-always']), api_names=True)
                assert not skipped & (allowed | always), (rid, failure, 'excused consumer', skipped & (allowed | always))
                results = {name: {'result': needs[name]} for name in jobs['ci-passed']['needs']
                           if name in skipped | {failed_build} or needs[name] != 'skipped'}
                passed, problems = finish.verdict(results, allowed, always, run.value(gate['full']) == 'true')
                assert not passed and len(problems) == len(skipped) + 1, (rid, failure, problems)
                results[failed_build]['result'] = 'success'
                assert not finish.verdict(results, allowed, always, run.value(gate['full']) == 'true')[0]


def check_product_test_output(matcher, jobs):
    """The parts wait for the job that compiles them, and CI passed excuses it only when Scope leaves it out."""
    finish, gate = load_finish(matcher, jobs)
    skips = runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))['full_non_test_skips']('merge_group')
    for ready, full, result in (
        *(('true', full, result) for full in ('true', 'false') for result in ('success', 'failure', 'cancelled', 'skipped')),
        ('false', 'false', 'skipped'),
    ):
        run = full_scope_run('merge_group', {'ready-build': ready, 'pr-full': full, 'pr-full-skips': json.dumps(skips)})
        assert run.runs(jobs['product-test-output']) == (ready == 'true')
        needs = run.with_results(jobs, {'product-test-output': result})
        works = ready == 'false' or result == 'success'
        assert {needs[job] for job in ('linux', 'product-tests')} == {'success' if works else 'skipped'}, (ready, full, result, needs)
        allowed = finish.parse_allowed(run.text(gate['allow-skipped']))
        always = finish.parse_allowed(run.text(gate['allow-skipped-always']), api_names=True)
        passed, problems = finish.verdict({name: {'result': needs[name]} for name in jobs['ci-passed']['needs']},
                                          allowed, always, run.value(gate['full']) == 'true')
        assert passed == works, (ready, full, result, problems)


def check_split_calls(matcher, jobs):
    routes = runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))
    policy = runpy.run_path(str(ROOT / 'scripts/renderer-tooling-selection.py'))
    finish, gate = load_finish(matcher, jobs)
    for event in ('pull_request', 'merge_group', 'push'):
        scope = full_scope_run(event, {'pr-full-skips': json.dumps(routes['full_non_test_skips'](event))})
        outcomes = scope.with_results(jobs, {})
        allowed = finish.parse_allowed(scope.text(gate['allow-skipped-always']), api_names=True)
        direct = finish.parse_allowed(scope.text(gate['allow-skipped']))
        needs = {job: {'result': outcomes[job]} for job in jobs['ci-passed']['needs']}
        passed, problems = finish.verdict(needs, direct, allowed, scope.value(gate['full']) == 'true')
        assert passed, (event, problems)
        skipped_ids = {name for name, result in outcomes.items() if result == 'skipped'}
        assert skipped_ids == LIBRARY_ONLY | {'terrain-pr-macos'} | {
            'pull_request': {'metal-test-output'}, 'merge_group': {'metal-pr-test-output'},
            'push': {'metal-test-output', 'metal-pr-test-output', 'base-checks'},
        }[event], (
            event, skipped_ids)
        skips = [jobs[name]['name'] for name in skipped_ids]
        for filename in ('cross-platform-gpu.yml', 'tooling-validation.yml', 'terrain-format.yml'):
            path = ROOT / '.github/workflows' / filename
            called = Document(filename, path.read_text()).read()
            groups, rows = set(), []
            for name, job in jobs.items():
                if job.get('uses', '').rsplit('/', 1)[-1] != filename:
                    continue
                given = scope.value(job['with'])
                inputs = {key: spec.get('default') for key, spec in called['on']['workflow_call']['inputs'].items()}
                context = ScopedRun({'github.event_name': event, 'github.run_id': 1, 'github.run_attempt': 1,
                                     **{f'inputs.{key}': value for key, value in (inputs | given).items()}})
                groups.add(context.text(called['concurrency']['group']))
                if outcomes[name] == 'skipped':
                    continue
                child_jobs = called['jobs']
                if filename == 'cross-platform-gpu.yml':
                    pick, = (step for step in child_jobs['legs']['steps'] if step.get('id') == 'pick')
                    env = tuple((key, context.text(value)) for key, value in pick['env'].items())
                    plan = execute(ROOT, pick['shell'], pick['run'], env)
                    rows.extend({row['leg'] for row in json.loads(plan['matrix'])['include']})
                    assert set(job['needs']) - {'metal-test-output'} == {'scope'} | {
                        f'native-build-{rid}' for rid in json.loads(plan['physics-rids'])}, (event, name, plan)
                    if given['legs'] == 'non-metal':
                        reference = execute(ROOT, pick['shell'], pick['run'], tuple(
                            (key, 'all' if key == 'WANT' else value) for key, value in env))
                    context.values.update({f"needs.legs.outputs.{key}": plan[re.search(r'outputs\.([\w-]+) }}$', value)[1]]
                                           for key, value in child_jobs['legs']['outputs'].items()
                                           if value.startswith('${{ steps.pick.outputs.')})
                elif filename == 'tooling-validation.yml':
                    select, = (step for step in child_jobs['select']['steps'] if step.get('id') == 'select')
                    sha = 'a' * 40
                    context.values.update({'github.sha': sha, 'inputs.ref': sha, 'inputs.trusted-ref': sha})
                    env = tuple((key, context.text(value)) for key, value in select['env'].items())
                    plan = execute(ROOT, select['shell'], select['run'], env)
                    rows.extend((suite, row['os']) for suite in policy['TOOLING_SUITES']
                                for row in json.loads(plan['matrix' if suite == 'renderer' else f'{suite}-matrix'])['include'])
                    context.values.update({f"needs.select.outputs.{key}": value for key, value in plan.items()})
                context.with_results(child_jobs, {})
                skips.extend(f"{job['name']} / {child.get('name', child_name)}"
                             for child_name, child in child_jobs.items()
                             if context.lookup('needs', child_name, 'result') == 'skipped')
            assert len(groups) == 2, (filename, event, groups)
            if filename == 'cross-platform-gpu.yml':
                assert Counter(rows) == {row['leg']: 1 for row in json.loads(reference['matrix'])['include']}
            if filename == 'tooling-validation.yml':
                assert Counter(rows) == Counter(
                    [('renderer', os) for os, _ in policy['PLATFORMS']] +
                    [(suite, 'ubuntu-26.04') for suite in policy['TOOLING_SUITES'] if suite != 'renderer'])
        assert set(skips) | skipped_ids == allowed, (event, skips, allowed)
        api = [{'id': 1, 'name': jobs['ci-passed']['name'], 'status': 'in_progress'}]
        api.extend({'id': index, 'name': name, 'status': 'completed', 'conclusion': 'skipped'}
                   for index, name in enumerate(sorted(skips), 2))
        assert finish.audit_jobs(api, 1, True, allowed) == ([], [], 1)


def merge_group_scope(scratch):
    """A runner of the scope step for one landing, whose native stage resolver finds or misses a retained stage."""
    workflow = (ROOT / '.github/workflows/product-ci.yml').read_text()
    step = workflow.split('      - name: Resolve build and test roots\n', 1)[1].split('\n      - uses: ', 1)[0]
    script = textwrap.dedent(step.split('        run: |\n', 1)[1])
    head = head_commit()
    event = scratch / 'merge-group.json'
    event.write_text(json.dumps({'action': 'checks_requested', 'merge_group': {'base_sha': head, 'head_sha': head}}))
    resolver = scratch / 'reuse-resolver'
    resolver.write_text(
        '#!/bin/sh\n'
        'if [ "$FIXTURE_RETAINED" = no ]; then exit 22; fi\n'
        'case "$*" in\n'
        '    "--host --allow-reused-objects --rid osx-arm64 --physics-qualification "*) printf "{}\\n" > "$6" ;;\n'
        '    "--host --allow-reused-objects --rid linux-x64 --world-data") ;;\n'
        '    "--host --allow-reused-objects --rid linux-arm64 --world-data") ;;\n'
        '    "--host --allow-reused-objects --rid win-x64"*) ;;\n'
        '    *) exit 2 ;;\n'
        'esac\n'
        'printf "%s\\n" "$FIXTURE_STAGE/lib/$4"\n'
    )
    resolver.chmod(0o755)
    stage = scratch / 'reuse-stage'
    for rid in RIDS:
        (stage / 'lib' / rid).mkdir(parents=True)
    (stage / 'inventory.json').touch()
    url = 'https://github.com/APKiwiOrg/KhaozEngine/actions/runs/10/attempts/2'
    tree = '2' * 40

    def scope_step(full, segments, vouch_routes, *, event_name='merge_group', retained='yes', run=run_step):
        temp = Path(tempfile.mkdtemp(dir=scratch))
        vouch = '' if vouch_routes is None else json.dumps(
            {'run': 10, 'attempt': 2, 'url': url, 'tree': tree, 'routes': vouch_routes})
        env = {**os.environ, 'FULL': str(full).lower(), 'SEGMENTS': json.dumps(segments),
               'SCOPE_REASON': 'Fixture scope', 'TESTED': 'false', 'TESTED_RUN': '', 'BASE_SHA': head,
               'SCOPE_EVENT': event_name, 'VOUCH': vouch, 'GITHUB_EVENT_PATH': str(event),
               'GITHUB_OUTPUT': str(temp / 'output'), 'GITHUB_STEP_SUMMARY': str(temp / 'summary'),
               'RUNNER_TEMP': str(temp), 'KE_NATIVE_STAGE_RESOLVER': str(resolver),
               'FIXTURE_STAGE': str(stage), 'FIXTURE_RETAINED': retained}
        run(script, env)
        outputs = dict(line.split('=', 1) for line in (temp / 'output').read_text().splitlines())
        return outputs, (temp / 'summary').read_text(), temp

    return scope_step, url, tree


FULL_ROUTES = ['gpu', 'nav', 'terrain', 'tooling']


def check_merge_group_reuse(scratch):
    scope_step, url, tree = merge_group_scope(scratch)
    outputs, summary, temp = scope_step(True, [], FULL_ROUTES, run=lambda command, env: subprocess.run(
        ['bash', '-e', '-c', command], cwd=ROOT, env=env, check=True, capture_output=True, text=True))
    assert outputs['group-reuse'] == 'true', outputs
    assert outputs['group-reuse-required'].split() == ['test-secrets', 'base-checks', 'gpu-pr-metal'], outputs
    assert 'renderer' in json.loads(outputs['pr-tooling-suites']) and outputs['native'] == 'false', outputs
    assert outputs['candidate'] == 'false' and outputs['pr-gpu'] == 'true', outputs
    assert json.loads(outputs['test-parts']) == [] and outputs['ready-build'] == 'false', outputs
    assert outputs['retained-osx-arm64'] == 'true' and outputs['retained-proof'] == 'true', outputs
    assert not any(outputs.get(f'retained-{rid}') for rid in ('linux-x64', 'win-x64')), outputs
    assert (temp / 'physics-retained/osx-arm64/inventory.json').is_file()
    assert (temp / 'physics-retained/qualification/osx-arm64.json').is_file()
    for text in (outputs['reason'], summary):
        assert url in text and tree in text and 'attempt 2' in text, text
    assert 'Test: secrets' in outputs['reason'] and 'test-secrets' in summary, (outputs['reason'], summary)


def check_merge_group_refusal(case, vouch_routes, options, scratch):
    scope_step, _, _ = merge_group_scope(scratch)
    outputs, summary, _ = scope_step(True, [], vouch_routes, **options)
    assert outputs['group-reuse'] == 'false' and outputs['group-reuse-required'] == '', (case, outputs)
    assert outputs['native'] == 'true' and 'Merge group reuse' not in summary, (case, outputs)
    assert json.loads(outputs['test-parts']) == planner()[0].full_test_parts(), (case, outputs)
    assert outputs['ready-build'] == 'true', (case, outputs)


def check_ready_build(scratch):
    """One job compiles for the parts only beside a native build and for more than one part."""
    scope_step, _, _ = merge_group_scope(scratch)
    for segments, retained, native, several in (
        (['map-doc', 'catalog'], 'yes', 'false', True),
        (['map-doc', 'catalog'], 'no', 'true', True),
        (['audio'], 'yes', 'true', False),
        (['map-doc'], 'no', 'true', False),
    ):
        outputs, _, _ = scope_step(False, segments, None, retained=retained)
        assert outputs['native'] == native, (segments, retained, outputs)
        assert (len(json.loads(outputs['test-parts'])) > 1) == several, (segments, retained, outputs)
        assert outputs['ready-build'] == str(several and native == 'true').lower(), (segments, retained, outputs)


def check_partial_merge_group_reuse(scratch):
    scope_step, _, _ = merge_group_scope(scratch)
    outputs, _, _ = scope_step(False, ['render'], ['gpu'])
    assert outputs['group-reuse'] == 'true', outputs
    assert outputs['group-reuse-required'].split() == ['test-secrets', 'base-checks', 'gpu-pr-metal'], outputs
    outputs, summary, _ = scope_step(False, ['audio'], [])
    assert outputs['group-reuse'] == 'true' and outputs['retained-proof'] == 'false', outputs
    assert outputs['group-reuse-required'].split() == ['test-secrets', 'base-checks'], outputs
    assert 'Runs Test: secrets, Test: against the base.' in outputs['reason'], outputs
    assert 'test-secrets' in summary, summary


def check_merge_group_jobs(scratch):
    workflow = (ROOT / '.github/workflows/product-ci.yml').read_text()
    finish = workflow_job(workflow, 'ci-passed')
    needs = set(re.search(r'^    needs: \[(.*)\]$', finish, re.M).group(1).split(', '))
    assert ({'scope', 'gpu-pr-metal', 'tooling-pr-macos', 'native-physics', 'native-worlddata'} | NATIVE_MANAGED) <= needs
    allow = finish.split('          allow-skipped: >-\n', 1)[1].split('\n          allow-skipped-always:', 1)[0]
    assert allow.strip().startswith("${{ needs.scope.result == 'success' && needs.scope.outputs.group-reuse == 'true' "
                                    "&& steps.carried-skips.outputs.jobs ||"), allow
    assert "'ci/gpu-by-dispatch') &&\n                steps.carried-skips.outputs.jobs ||" in allow, allow
    check_carried_skips(finish, needs, scratch)
    full = finish.split('          full: >-\n', 1)[1].split('\n          segments:', 1)[0]
    for reuse, group_reuse, expected in (('true', 'false', 'false'), ('false', 'true', 'false'),
                                         ('false', 'false', 'true')):
        run = ScopedRun({'github.event_name': 'merge_group', 'needs.scope.outputs.pr-full': 'true',
                         'needs.scope.outputs.reuse': reuse, 'needs.scope.outputs.group-reuse': group_reuse})
        assert run.value(full) == expected, (reuse, group_reuse)
    for job, gate in (('linux', "group-reuse != 'true'"), ('product-tests', "group-reuse != 'true'"),
                      ('product-test-output', "ready-build == 'true'"),
                      ('tooling', "group-reuse != 'true'"),
                      ('gpu-test-output', "group-reuse != 'true'"),
                      ('water-x64', "group-reuse != 'true'"), ('water-arm64', "group-reuse != 'true'"),
                      ('terrain-pr', "group-reuse != 'true'"),
                      ('terrain-pr-macos', "group-reuse != 'true'"),
                      ('gpu-pr', "group-reuse != 'true'"), ('tooling-pr', "group-reuse != 'true'"),
                      *((name, "native == 'true'") for name in sorted(NATIVE_BUILDS)),
                      *((name, f"needs.{name.replace('managed', 'build')}.result == 'success'")
                        for name in sorted(NATIVE_MANAGED)),
                      ('native-physics', "native == 'true'"), ('native-worlddata', "native == 'true'"),
                      ('native-lint', "native == 'true'"), ('native-tidy', "native == 'true'"),
                      ('native-sanitized', "native == 'true'"), ('native-pack', "native == 'true'"),
                      ('native-smoke', 'needs: [scope, native-pack]'),
                      ('native-smoke-unsupported', 'needs: [scope, native-pack]'),
                      ('native-gpu-linux-x64', "needs.gpu-test-output.result == 'success'"),
                      ('native-gpu-faults-linux-x64', "needs.gpu-test-output.result == 'success'"),
                      ('native-gpu-sanitized-linux-x64', "needs.gpu-test-output.result == 'success'")):
        assert gate in workflow_job(workflow, job), job
    gpu = workflow_job(workflow, 'gpu-pr-metal')
    assert 'legs: metal-native' in gpu
    tooling = workflow_job(workflow, 'tooling-pr-macos')
    assert "group-reuse != 'true'" in tooling
    assert """renderer-platforms: '["macos-26"]'""" in tooling
    assert """product-pr-suites: '["renderer"]'""" in tooling

    jobs = Document('product-ci.yml', workflow).read()['jobs']
    for metal, renderer in ((True, True), (True, False), (False, True), (False, False)):
        outputs = {'native': 'false', 'candidate': 'false', 'group-reuse': 'true',
                   'ready-build': 'false', 'pr-gpu': str(metal).lower(),
                   'pr-tooling-suites': '["renderer"]' if renderer else '["nav"]'}
        results = full_scope_run('merge_group', outputs).with_results(jobs, {})
        expected = {'scope', 'test-secrets', 'base-checks', 'ci-passed'}
        if metal:
            expected.add('gpu-pr-metal')
        passed = {name for name, result in results.items() if result == 'success'}
        assert passed == expected, (metal, renderer, passed ^ expected)
        # A landing that reuses no run still draws the tooling's device tests on a Mac.
        results = full_scope_run('merge_group', outputs | {'group-reuse': 'false', 'windows-test-stage': 'retained'}).with_results(jobs, {})
        assert (results['tooling-pr-macos'] == 'success') == renderer, results
        assert results['windows-test-output'] == results['windows-tests'] == 'success', results


def check_headless_tooling():
    """The headless suite runs on a Mac at night, before a benchmark and by dispatch, and on the other systems always."""
    steps = Document('tooling-validation.yml', (ROOT / '.github/workflows/tooling-validation.yml').read_text()).read()['jobs']['renderer']['steps']
    steps = {step['name']: step for step in steps if 'name' in step}
    for system, runner in (('macos-26', 'macOS'), ('ubuntu-26.04', 'Linux'), ('windows-latest', 'Windows')):
        for event in ('pull_request', 'merge_group', 'push', 'schedule', 'workflow_dispatch'):
            run = ScopedRun({'github.event_name': event, 'matrix.os': system, 'runner.os': runner})
            assert run.holds(run.condition(steps['Test: renderer-headless']['if'])) == (
                system != 'macos-26' or event not in ('pull_request', 'merge_group')), (system, event)
            for name in ('Test: renderer-fft', 'Test: renderer-controls'):
                assert run.holds(run.condition(steps[name]['if'])) == (runner != 'Windows'), (name, system, event)


def check_native_reference_growth(matcher, rules, manifest):
    build, repository = planner()
    graph = deepcopy(repository.graph)
    assert build.audit_rules(manifest, graph, full=True)
    check_bench_physics_staging((ROOT / '.github/workflows/gpu-hosted-bench.yml').read_text(), graph)

    render, = manifest['render']['roots']
    driver, = manifest['compile-windows-console-driver']['roots']
    gpu_roots = manifest['render']['roots'] + manifest['map-editor']['roots']
    assert driver not in build.closure(graph, gpu_roots)
    full, segments, _ = matcher.select(rules, [str(Path(driver).with_name('Source.cs'))])
    assert not full and not {'render', 'map-editor'}.intersection(segments)
    graph[render].add(driver)
    assert driver in build.closure(graph, gpu_roots)
    try:
        build.audit_rules(manifest, graph, full=True)
    except ValueError:
        return
    raise AssertionError('Native scope audit accepted a stale render closure after adding a reference')


def scope_inputs(workflow, rules):
    match = re.search(r"^\s+uses: \./\.github/actions/native-ci-scope\n\s+with:\n"
                      r"\s+segments: '([^\n]+)'(?:\n\s+base-events: ([^\n]+))?", workflow, re.M)
    assert match, 'Expected a native scope caller with a literal segment list'
    segments = json.loads(match[1])
    assert isinstance(segments, list) and segments and all(isinstance(item, str) for item in segments)
    assert len(segments) == len(set(segments)) and set(segments) <= rules.segments.keys(), segments
    return segments, tuple(match[2].split()) if match[2] else ()


NON_CODE = re.compile(r'//[^\n]*|/\*.*?\*/|("{3,}).*?\1|@"(?:""|[^"])*"|'
                      r'"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'', re.S)
FACT_TYPE = re.compile(r'\bclass\s+(\w+Attribute)\s*:\s*(?:[\w.]+\.)?'
                       r'(?:FactAttribute|TheoryAttribute)\s*(?:,\s*[\w.]+\s*)*\{')
TEST_GATE = re.compile(r'\b(?:GpuTestGate\s*\.\s*SkipReason\s*\(|'
                       r'Environment\s*\.\s*GetEnvironmentVariable\(\s*"KE_GPU_TESTS"\s*\))')


def class_body(source, start):
    depth = 1
    for brace in re.compile(r'[{}]').finditer(source, start):
        depth += 1 if brace[0] == '{' else -1
        if not depth:
            return source[start:brace.start()]
    raise AssertionError('Unclosed test attribute class')


def source_code(path):
    return NON_CODE.sub(lambda match: match[0] if match[0] == '"KE_GPU_TESTS"' else ' ',
                        (ROOT / path).read_text())


def sources_naming(*words):
    """The tracked C# files that hold one of the words, found in the index so that only edited files are opened."""
    options = {'cwd': ROOT, 'capture_output': True, 'text': True, 'check': True}
    words = [option for word in words for option in ('-e', word)]
    found = subprocess.run(['git', 'grep', '--cached', '-lzF', *words, '--', '*.cs'], **options).stdout
    edited = subprocess.run(['git', 'ls-files', '-mz', '--', '*.cs'], **options).stdout
    return sorted({Path(path) for path in (found + edited).split('\0') if path})


def device_tests(canonical, manifest):
    test_roots = {
        Path(path).parent: path for entry in manifest.values() if entry['role'] == 'test'
        for path in entry['roots'] if path in canonical
    }

    def test_root(path):
        return next((test_roots[parent] for parent in path.parents if parent in test_roots), None)

    gated = {declaration[1].removesuffix('Attribute')
             for path in sources_naming('FactAttribute', 'TheoryAttribute')
             if test_root(path) or path.parts[0] == 'KhaozEngine.TestSupport.Gpu'
             for code in [source_code(path)] for declaration in FACT_TYPE.finditer(code)
             if TEST_GATE.search(class_body(code, declaration.end()))}
    assert {'GpuFact', 'GpuTheory'} <= gated, gated
    names = '|'.join(re.escape(name) for name in sorted(gated))
    use = re.compile(r'\[(?:[^\[\]\r\n]*,)?\s*'
                     rf'(?:[\w.:]+\.)?(?:{names})(?:Attribute)?(?=\s*[\](,])')
    roots = set()
    for path in sources_naming(*gated):
        root = test_root(path)
        if root and root not in roots and use.search(source_code(path)):
            roots.add(root)
    return roots, use


def check_gpu_traits(canonical, manifest):
    """A landing selects by the trait, so an attribute that needs a device has to give it in every ordinary project."""
    roots = {str(Path(path).parent) for entry in manifest.values() if entry['role'] == 'test' for path in entry['roots'] if path in canonical}
    for path in sources_naming('GpuTestGate'):
        if path.parts[0] not in roots - {'KhaozEngine.Render.Tests'} and path.parts[0] != 'KhaozEngine.TestSupport.Gpu':
            continue
        code = (ROOT / path).read_text()
        for declaration in FACT_TYPE.finditer(code):
            if TEST_GATE.search(class_body(code, declaration.end())):
                assert re.search(r'\[TraitDiscoverer\([^\]]*\)\]\s*(?:\w+\s+)*$', code[:declaration.start()]), (path, declaration[1])


def runs_path(matcher, rules, requested, path):
    full, segments, _ = matcher.select(rules, [path])
    return full or bool(set(requested).intersection(segments))


def assert_external_routes(matcher, rules, requested, workflow, paths):
    # Include scripts run directly by shell steps, even when their command uses substitution.
    commands = re.compile(r'(?:\b(?:python3|bash|sh)\s+(?:-B\s+)?|\./)'
                          r'(scripts/[\w./-]+\.(?:sh|py|ps1))\b')
    external = set(paths) | set(commands.findall(workflow))
    missed = sorted(path for path in external if not runs_path(matcher, rules, requested, path))
    assert not missed, f'Native inputs outside scope: {missed}'


def check_scope_request(matcher, rules, requested, scratch):
    action = (ROOT / '.github/actions/native-ci-scope/action.yml').read_text()
    route = textwrap.dedent(action.split('      run: |\n', 1)[1])
    output = scratch / 'gpu-scope-output'

    def invoke(value, full, affected, reason='', cwd=ROOT):
        output.write_text('')
        return subprocess.run(
            ['bash', '-c', route],
            env={**os.environ, 'FULL': str(full).lower(), 'AFFECTED': json.dumps(affected),
                 'REQUESTED': value, 'REASON': reason, 'GITHUB_OUTPUT': str(output),
                 'GITHUB_STEP_SUMMARY': str(scratch / 'gpu-scope-summary')},
            cwd=cwd, text=True, capture_output=True,
        )

    for path, expected in (
        ('README.md', 'false'),
        ('KhaozEngine.Render.Tests/Gpu/Source.cs', 'true'),
        ('KhaozEngine.TileEdit.Tests/RenderServiceTests.cs', 'true'),
        ('KhaozEngine.WorldMap.Gui.Tests/WorldMapViewSnapshotGoldenTests.cs', 'true'),
        ('tools/Renderer.Perf.Tooling.Tests/Gpu/RendererPerf/RendererPerfWaterOpticsRecipeTests.cs', 'false'),
    ):
        full, segments, reason = matcher.select(rules, [path])
        result = invoke(json.dumps(requested), full, segments, reason)
        assert result.returncode == 0, result.stderr
        assert output.read_text().splitlines() == [f'selected={expected}'], path

    for invalid in ('bad json', '[]', '{"segment":"render"}', '["render", 1]', '["full"]', '["native-segment-missing"]'):
        result = invoke(invalid, True, list(rules.segments))
        assert result.returncode != 0 and not output.read_text()
        assert invalid in result.stderr, result.stderr
    result = invoke(json.dumps(requested), True, [], cwd=scratch)
    assert result.returncode == 0 and output.read_text().splitlines() == ['selected=true']


def check_gpu_push_base(matcher, requested, base_events):
    # A failed relevant push followed by a green narrowed dispatch must still be visible
    # in subsequent prose diffs until an eligible run covers the changed tree.
    repo = 'owner/engine'
    path = '.github/workflows/product-ci.yml'
    workflow = matcher.Workflow(repo, path, 'main', 'current', base_events)
    a, b, c, d = (letter * 40 for letter in 'abcd')
    rules = (ROOT / '.github/ci-scope.txt').read_text()
    changed = b'KhaozEngine.TileEdit.Tests/RenderServiceTests.cs\0README.md\0'
    prose = b'README.md\0'

    def run(event, conclusion, sha, minute):
        time = f'2026-01-01T01:{minute:02}:00Z'
        return {'event': event, 'conclusion': conclusion, 'head_sha': sha, 'id': minute,
                'created_at': time, 'updated_at': time, 'path': path,
                'repository': {'full_name': repo}, 'head_repository': {'full_name': repo}}

    def git(args):
        if args[0] in ('cat-file', 'merge-base'):
            return 0, b''
        if args[0] == 'rev-parse':
            return 1, b''
        assert args[0] == 'diff', args
        return 0, changed if args[-1].startswith(a + '..') else prose

    history = [run('push', 'success', a, 1), run('push', 'failure', b, 2),
               run('workflow_dispatch', 'success', b, 3)]

    def fetch(_endpoint):
        return {'workflow_runs': history}

    for head in (c, d):
        decision = matcher.decide('push', {}, 'branch', rules, head, git, fetch, workflow)
        assert not decision.full and set(decision.segments).intersection(requested), (head, decision)
        history.append(run('push', 'failure', head, len(history) + 1))
    history.pop()
    history[-1]['conclusion'] = 'success'
    decision = matcher.decide('push', {}, 'branch', rules, d, git, fetch, workflow)
    assert not decision.full and not decision.segments, decision

    history.append(run('workflow_dispatch', 'failure', c, 5))
    assert matcher.decide('push', {}, 'branch', rules, d, git, fetch, workflow).full


def check_gpu_scope(matcher, rules, manifest, canonical, scratch):
    workflow = (ROOT / '.github/workflows/cross-platform-gpu.yml').read_text()
    requested = sorted(runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))['GPU_SEGMENTS'])
    product = (ROOT / '.github/workflows/product-ci.yml').read_text()
    base_events = tuple(re.search(r'^          base-events: (.+)$', product, re.M)[1].split())
    assert base_events == ('push', 'merge_group'), base_events
    check_gpu_push_base(matcher, requested, base_events)
    gpu_roots, use = device_tests(canonical, manifest)
    assert all(manifest[segment]['role'] == 'test' for segment in requested), requested
    selected = {path for segment in requested for path in manifest[segment]['roots']}
    assert selected == gpu_roots, f'GPU segment roots differ from device tests: {sorted(selected ^ gpu_roots)}'
    shards = runpy.run_path(str(ROOT / 'scripts/gpu-test-shards.py'))
    drawn = shards['gpu_test_projects'](ROOT / 'KhaozEngine.slnx')
    assert drawn == gpu_roots, f'A landing finds other projects that draw: {sorted(drawn ^ gpu_roots)}'
    assert gpu_roots - {shards['RENDER_PROJECT']} <= shards['landing_projects'](ROOT / 'KhaozEngine.slnx')
    check_gpu_traits(canonical, manifest)
    outside = 'tools/Renderer.Perf.Tooling.Tests/Gpu/RendererPerf/RendererPerfWaterOpticsRecipeTests.cs'
    assert use.search(source_code(outside)) and not any(
        outside.startswith(str(Path(project).parent) + '/') for project in canonical
    ), outside
    check_scope_request(matcher, rules, requested, scratch)
    assert_external_routes(matcher, rules, requested, workflow, (
        'KhaozEngine.slnx', 'Directory.Packages.props', 'nuget.config',
        'KhaozEngine.Showcase/assets/dungeon/dungeon_stair.glb',
        'KhaozEngine.MapDoc.Tests/Foliage/FarFoliageGenerationFixtures.cs',
        'KhaozEngine.MapDoc.Tests/FormatFourFixtures.cs',
        'KhaozEngine.MapDoc.Physics.Tests/NativeWorldFixtures.Nested.cs',
        'docs/examples/EquipmentCoverageConsumer.cs',
    ))
    selector, golden = workflow.split('\n  gpu-golden:\n', 1)
    _, matrix_steps = golden.split('    steps:\n', 1)
    matrix_steps = matrix_steps.split('\n  gpu-full-suite:', 1)[0]
    for name in ('cross-platform-gpu', 'terrain-format', 'tooling-validation'):
        triggers = (ROOT / f'.github/workflows/{name}.yml').read_text().split('\non:\n', 1)[1]
        assert re.search(r'^  workflow_call:', triggers, re.M) and not re.search(r'^  push:', triggers, re.M), name
    assert 'matrix.skip' not in matrix_steps and 'Report the GPU skip' not in matrix_steps

    legs_job = selector.split('\n  metal-test-output:\n', 1)[0]
    pick = textwrap.dedent(legs_job.split('      - id: pick\n', 1)[1].split('        run: |\n', 1)[1])
    output = scratch / 'gpu-leg-output'
    for event, metal_shards in (
        ('pull_request', {''}),
        ('merge_group', {'projects-1', 'render-1', 'render-2'}),
        ('push', {''}),
    ):
        output.write_text('')
        subprocess.run(
            ['bash', '-c', pick],
            env={**os.environ, 'WANT': 'all', 'EVENT': event, 'RENDERER': 'ordinary', 'BAKE': 'false',
                 'RENDER_FILTER': '', 'GITHUB_OUTPUT': str(output)},
            cwd=ROOT, check=True, capture_output=True,
        )
        values = dict(line.split('=', 1) for line in output.read_text().splitlines())
        rows = json.loads(values['matrix'])['include']
        metal = [row for row in rows if row['backend'] == 'metal-native']
        software = [row for row in rows if row['backend'] != 'metal-native']
        assert len(metal) == len(metal_shards) and {row['shard'] for row in metal} == metal_shards, event
        assert all(row['full'] == (event != 'pull_request') for row in metal), event
        assert {row['leg'] for row in software} == {'windows-vulkan-native', 'vulkan-native'}, event
        assert {row['provider'] for row in rows} == {'stock'}, event
        assert len(software) == 2 and all(row['shard'] == '' and not row['full'] for row in software), event
        assert [row['backend'] for row in json.loads(values['sharded'])] == (
            ['metal-native'] if event == 'merge_group' else []), event
        assert values['sync'] == '[]' and values['candidate'] == 'false'
        assert set(json.loads(values['physics-rids'])) == {'linux-x64', 'osx-arm64', 'win-x64'}, event


def check_metal_test_output(matcher, scratch):
    producer = "metal-test-output"
    pr_producer = "metal-pr-test-output"
    product = Document("product-ci.yml", (ROOT / ".github/workflows/product-ci.yml").read_text()).read()["jobs"]
    workflow = (ROOT / ".github/workflows/cross-platform-gpu.yml").read_text()
    gpu = Document("cross-platform-gpu.yml", workflow).read()["jobs"]
    routes = runpy.run_path(str(ROOT / "scripts/ci_product_pr_routes.py"))
    finish = runpy.run_path(str(Path(matcher.__file__).resolve().parent.parent / "ci-finish/finish.py"))
    verdict = finish["verdict"]
    finish_inputs, = [step["with"] for step in product["ci-passed"]["steps"] if "allow-skipped" in step.get("with", {})]
    assert product[producer]["needs"] == "scope" and producer in product["ci-passed"]["needs"]
    assert producer in product["gpu-pr-metal"]["needs"] and producer in gpu["gpu-golden"]["needs"]
    assert not {producer} & {*product["gpu-pr"]["needs"], *product["gpu-pr"]["with"]}, "only Metal waits for its test output"
    def require_pr_verdict(jobs):
        waits = {name for name, job in jobs.items() if pr_producer in job.get("needs", [])}
        assert waits == {"ci-passed"}, ("CI passed alone waits for the PR Metal build", waits)

    require_pr_verdict(product)
    broken = {**product, "ci-passed": {**product["ci-passed"], "needs": [
        job for job in product["ci-passed"]["needs"] if job != pr_producer]}}
    catches_metal_fault("CI passed alone waits for the PR Metal build", require_pr_verdict, broken)
    assert product[producer]["steps"][-1]["uses"] == gpu[producer]["steps"][-1]["uses"]
    assert product[pr_producer]["steps"][-1]["uses"] == product[producer]["steps"][-1]["uses"]
    assert product[pr_producer]["needs"] == "scope" and product[pr_producer]["runs-on"].startswith("ubuntu-")
    landing = runpy.run_path(str(ROOT / "scripts/gpu-test-shards.py"))["METAL_LANDING"]
    assert product[producer]["steps"][-1]["with"] == {"plan": landing}
    assert product[pr_producer]["steps"][-1]["with"]["plan"] == landing
    uploads = [step for step in Document("action.yml", (ROOT / ".github/actions/metal-test-output/action.yml").read_text())
               .read()["runs"]["steps"] if "upload-artifact" in step.get("uses", "")]
    archives = runpy.run_path(str(ROOT / "scripts/metal-test-output.py"))["archives"]
    for plan in (landing, "metal-native", "native-managed"):
        run = ScopedRun({"inputs.plan": plan})
        kept = {step["with"]["name"] for step in uploads if "if" not in step or run.holds(run.condition(step["if"]))}
        expected = ({"native-managed-test-output-osx-arm64"} if plan == "native-managed"
                    else {f"metal-tests-{name}" for name in archives(plan)})
        assert kept == expected, (plan, kept)
    for upload in uploads:
        name = upload["with"]["name"]
        archive = "native-managed" if name == "native-managed-test-output-osx-arm64" else name.removeprefix("metal-tests-")
        assert {Path(path).name for path in upload["with"]["path"].splitlines()} == {f"{archive}.tar.zst", "tree.txt"}
    pick = next(step["run"] for step in gpu["legs"]["steps"] if step.get("id") == "pick")
    landed = {"render-1": "render", "render-2": "render", "projects-1": "projects-1"}
    selected = {**landed, "rest": "rest"}

    def matrix(event, source, carried, use_output, plan_for, provider, renderer, expected):
        output = scratch / "metal-gpu-plan"
        output.write_text("")
        subprocess.run(["bash", "-c", pick], cwd=ROOT, check=True, capture_output=True, env={
            **os.environ, "EVENT": event, "WANT": "metal-native", "PLAN_FOR": plan_for, "RENDERER": renderer,
            "METAL_IMPLEMENTATION": provider, "VULKAN_IMPLEMENTATION": "stock", "BAKE": "false",
            "RENDER_FILTER": "", "GITHUB_OUTPUT": str(output),
        })
        values = dict(line.split("=", 1) for line in output.read_text().splitlines())
        context = ScopedRun({
            "inputs.pr-stage-source": source, "inputs.metal-test-output": use_output, "needs.legs.result": "success",
            "inputs.metal-test-output-run": "310" if carried else "",
            "needs.legs.outputs.metal_test_output": values["metal_test_output"],
        })
        standalone = context.holds(context.condition(gpu[producer]["if"]))
        assert standalone == (bool(expected) and not source), (event, carried, provider)
        for result in ("success", "failure", "cancelled", "skipped") if standalone else ("skipped",):
            context.values[f"needs.{producer}.result"] = result
            assert context.holds(context.condition(gpu["gpu-golden"]["if"])) == (
                not standalone or result == "success"
            ), (event, result)
        assert values["metal_plan"] == (landing if "merge_group" in (event, plan_for) else "metal-native"), (event, provider)
        context.values["needs.legs.outputs.metal_plan"] = values["metal_plan"]
        assert context.value(gpu[producer]["steps"][-1]["with"]["plan"]) == values["metal_plan"]
        actual = {}
        for row in json.loads(values["matrix"])["include"]:
            context.values["matrix.metalOutput"] = row.get("metalOutput")
            if archive := context.value(gpu["gpu-golden"]["env"]["METAL_TEST_OUTPUT"]):
                assert row["provider"] == "stock" and not row.get("nativeRenderer") and not row["metalEvidence"], row
                actual[row["shard"]] = archive
        assert actual == expected, (event, carried, provider, renderer, actual)

    for case in (
        ("pull_request", "current", False, False, "", "stock", "ordinary", {}),
        ("push", "retained", False, False, "", "stock", "ordinary", {}),
        ("merge_group", "current", False, True, "", "stock", "ordinary", landed),
        ("merge_group", "retained", True, False, "", "stock", "ordinary", landed),
        ("workflow_dispatch", "", False, False, "merge_group", "stock", "ordinary", landed),
        ("workflow_dispatch", "", False, False, "", "both", "ordinary", {}),
        ("workflow_dispatch", "", False, False, "", "stock", "native", {}),
        ("schedule", "", False, False, "", "stock", "both", selected),
    ):
        matrix(*case)

    for event, carried, gpu_selected, full in (
        ("merge_group", False, True, True), ("merge_group", True, True, False),
        ("merge_group", False, False, False), ("pull_request", False, True, True),
        ("pull_request", False, False, False),
        ("pull_request", False, True, False), ("push", False, True, True),
        ("workflow_dispatch", False, False, True), ("schedule", False, False, True),
    ):
        required = {producer: event == "merge_group" and gpu_selected and not carried,
                    pr_producer: event == "pull_request" and gpu_selected}
        active = next((job for job, selected in required.items() if selected), None)
        for result in ("success", "failure", "cancelled", "skipped") if active else ("skipped",):
            outcomes = {job: result if job == active else "skipped" for job in required}
            run = ScopedRun({
                "github.event_name": event,
                "needs.scope.result": "success", "needs.scope.outputs.reuse": "false",
                "needs.scope.outputs.group-reuse": str(carried).lower(), "needs.scope.outputs.native": "false",
                "needs.scope.outputs.group-reuse-run": "310" if carried else "",
                "needs.scope.outputs.pr-gpu": str(gpu_selected).lower(),
                "needs.scope.outputs.pr-full": str(full).lower(),
                "needs.scope.outputs.pr-full-skips": json.dumps(routes["full_non_test_skips"](event)),
                "needs.scope.outputs.segments": "[]", "needs.scope.outputs.pr-tooling-suites": "[]",
                "steps.carried-skips.outputs.jobs": f"{producer} {pr_producer}",
                **{f"needs.{job}.result": outcome for job, outcome in outcomes.items()},
            })
            for job, selected in required.items():
                assert run.runs(product[job]) == selected, (event, job)
            assert run.runs(product["gpu-pr-metal"]) == (gpu_selected and (not required[producer] or result == "success"))
            assert run.value(product["gpu-pr-metal"]["with"][producer]) == (outcomes[producer] == "success")
            assert run.text(product["gpu-pr-metal"]["with"]["metal-test-output-run"]) == ("310" if carried else "")
            allowed = run.text(finish_inputs["allow-skipped"]).split()
            always = json.loads(run.text(finish_inputs["allow-skipped-always"]) or "[]")
            passed, problems = verdict({job: {"result": outcome} for job, outcome in outcomes.items()}, allowed, always, full)
            assert passed == (not active or result == "success"), ("CI passed requires the selected Metal build", event, result, problems)


def catches_metal_fault(guard, check, *arguments):
    try:
        check(*arguments)
    except AssertionError as failure:
        assert failure.args[0][0] == guard, failure
    else:
        raise AssertionError(f"{guard} let the planted fault pass")


def check_metal_reused_archive(scratch):
    path = ROOT / ".github/workflows/cross-platform-gpu.yml"
    steps = Document(path.name, path.read_text()).read()["jobs"]["gpu-golden"]["steps"]
    fetch, verify, local, stage, build = (next(step for step in steps if step.get("name") == name) for name in (
        "Download the managed Metal shard from the PR run", "Check the PR archive tree before using the managed Metal shard",
        "Download the managed Metal shard", "Stage the managed output and verified Mac library", "Build the shard in Release"))
    assert steps.index(fetch) < steps.index(verify) < steps.index(stage)
    prebuilt_steps = [step for step in steps if step.get("name") in (
        "Select the shard build inputs", "Test: native physics canary")]
    assert len(prebuilt_steps) == 2
    archive_dir = scratch / "metal-test-output"
    archive_dir.mkdir()
    archive = archive_dir / "render.tar.zst"
    marker = archive_dir / "tree.txt"
    checkout_tree = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"], cwd=ROOT, text=True).strip()
    def decide(case, outcome, have_archive, tree, use, download=fetch, select=verify):
        run_id = "310"
        context = ScopedRun({"inputs.metal-test-output-run": run_id, "github.run_id": "320",
                             "steps.pr-metal-output.outcome": outcome, "env.METAL_TEST_OUTPUT": "render"})
        assert context.runs(download) and download["continue-on-error"] is True, case
        assert context.text(download["with"]["run-id"]) == run_id, ("the fetch uses the vouching PR run ID", case)
        assert context.runs(select) and not context.runs(local), case
        archive.unlink(missing_ok=True)
        marker.unlink(missing_ok=True)
        if have_archive:
            archive.write_bytes(b"managed output")
        if tree is not None:
            marker.write_text(tree + "\n")
        updates, summary = scratch / "outputs", scratch / "summary"
        updates.write_text("")
        summary.write_text("")
        env = {key: context.text(value) for key, value in select["env"].items()}
        decision = subprocess.run(["bash", "-c", select["run"]], check=True, capture_output=True, text=True, cwd=ROOT,
                                  env={**os.environ, **env, "METAL_TEST_OUTPUT": "render", "RUNNER_TEMP": str(scratch),
                                       "GITHUB_OUTPUT": str(updates), "GITHUB_STEP_SUMMARY": str(summary)})
        for line in updates.read_text().splitlines():
            key, value = line.split("=", 1)
            context.values[f"steps.{verify['id']}.outputs.{key}"] = value
        assert (context.runs(stage), context.runs(build)) == (use, not use), ("tree check and local fallback", case)
        for candidate in prebuilt_steps:
            assert context.value(candidate["env"]["PREBUILT"]) == use, (case, candidate["name"])
        lines = decision.stdout.splitlines()
        assert len(lines) == 1 and summary.read_text() == decision.stdout and lines[0].startswith("Metal tests: ") and (
            run_id in lines[0] and ("fetched" if use else "compiled") in lines[0]), (
            "one Metal test source line in the log and job summary", case, lines)
        assert not use or checkout_tree in lines[0], (case, lines)

    matching = ("same tree", "success", True, checkout_tree, True)
    different = ("wrong tree", "success", True, "0" * len(checkout_tree), False)
    missing = ("missing archive", "success", False, checkout_tree, False)
    for case in (matching, different, missing, ("missing tree record", "success", True, None, False),
                 ("failed download", "failure", True, checkout_tree, False)):
        decide(*case)

    wrong_run = {**fetch, "with": {**fetch["with"], "run-id": "${{ github.run_id }}"}}
    catches_metal_fault("the fetch uses the vouching PR run ID", decide, *matching, wrong_run)
    script = verify["run"]
    for case, removed, guard in (
        (different, ' || [[ "$archive_tree" != "$tree" ]]', "tree check and local fallback"),
        (missing, 'echo \'fallback=true\' >> "$GITHUB_OUTPUT"', "tree check and local fallback"),
        (matching, '''printf 'Metal tests: %s\\n' "$message" | tee -a "$GITHUB_STEP_SUMMARY"''',
         "one Metal test source line in the log and job summary"),
    ):
        catches_metal_fault(guard, decide, *case, fetch, {**verify, "run": script.replace(removed, "", 1)})


def check_native_call_sites(matcher, rules, manifest, scratch):
    shared_build = ('Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'nuget.config')
    files = {
        'foliage-conformance': (
            'KhaozEngine.slnx', 'scripts/outside-solution-projects.py', '.github/ci-projects.json',
            'KhaozEngine.Showcase/assets/dungeon/dungeon_stair.glb',
            'docs/examples/EquipmentCoverageConsumer.cs', 'test-shared/CapacityDemandProbe.cs',
        ),
        'terrain-format': (
            'KhaozEngine.TileWorld.Physics.Tests/Fixtures/ContactTerrainFormatFour.navbake',
            'KhaozEngine.Game.Tests/Locomotion/Contacts/LocomotionStateBits.cs',
            'KhaozEngine.Movement.Tests/Fixtures/ArrivalReference.cs',
            'test-shared/WaterPrismCensus/WaterPrismScenario.cs',
        ),
        'windows-console': tuple(path.relative_to(ROOT).as_posix()
                                 for path in (ROOT / 'tools/WindowsConsoleProbe/Shared').glob('*.cs')),
    }
    assert files['windows-console'], 'Expected shared Windows console sources'
    for name, external in files.items():
        workflow = (ROOT / f'.github/workflows/{name}.yml').read_text()
        requested, base_events = scope_inputs(workflow, rules)
        expected_events = () if name == 'terrain-format' else ('push', 'schedule', 'workflow_dispatch', 'merge_group')
        assert base_events == expected_events, (name, base_events)
        assert_external_routes(matcher, rules, requested, workflow, (*shared_build, *external))
        roles = {'test', 'compile'} if name == 'windows-console' else {'test'}
        assert {manifest[segment]['role'] for segment in requested} == roles, requested
        roots = {role: {path for segment in requested if manifest[segment]['role'] == role
                        for path in manifest[segment]['roots']} for role in roles}
        expected = {'test': set(re.findall(r'\bdotnet test ([\w./-]+\.csproj)\b', workflow))}
        if name == 'windows-console':
            smoke = (ROOT / 'scripts/tests/windows-console-smoke.ps1').read_text()
            targets = re.search(r"foreach \(\$head in @\(([^)]+)\)\)", smoke)[1]
            expected['compile'] = {f'tools/WindowsConsoleProbe/{target}.csproj'
                                   for target in re.findall(r"'([^']+)'", targets)}
            built = re.search(r"scripts/ci-product-build\.py false '([^']+)'", workflow)
            assert built, 'Expected a managed Windows planner call'
            assert set(json.loads(built[1])) == {segment for segment in requested if manifest[segment]['role'] == 'test'}
        assert all(expected.values()) and roots == expected, (name, roots, expected)
        # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/1910
        if name == 'terrain-format':
            product = (ROOT / '.github/workflows/product-ci.yml').read_text()
            terrain = Document('product-ci.yml', product).read()['jobs']
            golden = Document('terrain-format.yml', workflow).read()['jobs']['golden']
            matrix = golden['strategy']['matrix']['os']
            for job, expected in (('terrain-pr', {'ubuntu-26.04', 'windows-2025'}),
                                  ('terrain-pr-macos', {'macos-26'})):
                run = ScopedRun({f'inputs.{key}': value for key, value in terrain[job]['with'].items()})
                assert set(run.value(matrix)) == expected
            for gpu in ('true', 'false'):
                run = ScopedRun({'needs.scope.result': 'success', 'needs.scope.outputs.reuse': 'false',
                                 'needs.scope.outputs.pr-terrain': 'true', 'needs.scope.outputs.native': 'false',
                                 'needs.scope.outputs.pr-gpu': gpu})
                assert run.runs(terrain['terrain-pr'])
                assert run.runs(terrain['terrain-pr-macos']) == (gpu == 'false')
        if name == 'foliage-conformance':
            assert '      skip-macos:' in workflow
            skip = workflow.split('      skip-macos:', 1)[1].split('\n    steps:', 1)[0]
            gpu_segments = runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))['GPU_SEGMENTS']
            assert set(re.findall(r"steps\.scope\.outputs\.segments\), '([^']+)'", skip)) == gpu_segments
            assert "github.event_name == 'merge_group' &&" in skip and "steps.scope.outputs.full == 'true'" in skip
            assert re.search(r'^        exclude: .*needs\.scope\.outputs\.skip-macos .*"macos-26"', workflow, re.M)
            build = re.search(r"scripts/ci-product-build\.py false '([^']+)'", workflow)
            assert build, 'Expected a foliage solution planner call'
            build_segments = json.loads(build[1])
            assert isinstance(build_segments, list) and len(build_segments) == len(requested)
            assert set(build_segments) == set(requested), (build_segments, requested)
            foliage = plan(False, build_segments, scratch)
            assert set(projects(scratch / 'product.slnx')) == set(foliage['test_roots']) == expected['test']


def check_solutions(matcher, rules, manifest, canonical, scratch):
    outside = subprocess.check_output(
        [sys.executable, '-B', str(ROOT / 'scripts/outside-solution-projects.py'), 'list'],
        cwd=ROOT, text=True,
    ).splitlines()
    full = plan(True, [], scratch)
    assert plan(True, [], scratch, run=planned_by_command) == full, 'The command must plan what this process plans'
    roots = projects(scratch / 'product.slnx')
    tests = projects(scratch / 'tests-default.slnx')
    assert sorted(roots) == sorted(canonical + outside)
    assert len(roots) == len(set(roots))
    assert len(tests) == 47 and len(outside) == 28
    assert sum(item['role'] == 'compile' for item in manifest.values()) - len(outside) == 12
    assert set(tests) == set(full['test_roots'])
    assert not set(tests) & set(outside)
    assert len(projects(scratch / 'water.slnx')) == 3
    heavy = {f'KhaozEngine.{name}.Tests/KhaozEngine.{name}.Tests.csproj'
             for name in ('MapDoc.Physics', 'Movement', 'TileWorld.Physics', 'WorldData')}
    assert set(full['arm64_test_roots']) == set(projects(scratch / 'arm64-tests-default.slnx')) == heavy
    assert set(projects(scratch / 'arm64-build.slnx')) == heavy | set(projects(scratch / 'water.slnx'))
    assert set(full['overlays']) == {'sql-accounts', 'sql-catalog', 'sql-server', 'water-kernel'}

    _, tokens, _ = matcher.select(rules, ['tools/Renderer.Perf.Tooling.Tests/Source.cs'])
    partial = plan(False, tokens, scratch)
    assert not partial['test_roots'] and not partial['overlays']
    assert projects(scratch / 'product.slnx') == sorted(
        item for token in tokens for item in manifest[token]['roots'])
    assert all(token.startswith('compile-') for token in tokens)
    empty = plan(False, [], scratch)
    assert empty['build_roots'] == [] and not empty['native']
    # A change of the terrain format alone reaches these tests and no water.
    alone = plan(False, ['world-data'], scratch)
    assert alone['arm64_test_roots'] == ['KhaozEngine.WorldData.Tests/KhaozEngine.WorldData.Tests.csproj']
    assert not alone['overlays'] and alone['native_test_rids'] == ['linux-arm64', 'linux-x64'], alone
    # The managed native job runs the few of these tests that need a Mac, so it has to run whenever the ARM64 job does.
    for segment in (*planner()[0].ARM64_SEGMENTS, 'water-kernel'):
        assert plan(False, [segment], scratch)['native'], segment


def check_product_test_parts(scratch):
    module, repository = planner()
    shader_tests, = repository.manifest['shader-build']['roots']
    reversed_manifest = repository._replace(manifest=dict(reversed(list(repository.manifest.items()))))
    for full, segments, expected_parts in (
        ('true', [], module.full_test_parts()),
        ('false', ['map-doc', 'audio', 'foundation'], [1, 2]),
        ('false', ['map-doc'], [1]),
        ('false', ['water-kernel'], [1]),
        ('false', ['compile-items-benchmark', 'tooling'], []),
    ):
        options = [full, json.dumps(segments), '--include-candidate-gate']
        selection = planned(options)
        assert selection['test_parts'] == expected_parts, (segments, selection['test_parts'])
        actual = []
        for index in selection['test_parts']:
            part = ['--test-part', f'{index}/{len(expected_parts)}']
            output = planned([*options, *part, '--solutions', str(scratch)])
            roots = output['test_roots']
            assert roots, (segments, index)
            actual.extend(roots)
            assert output['build_roots'] == output['output_roots'] == roots == selection['test_part_roots'][index - 1], (segments, index)
            assert output['shader_build'] == (shader_tests in roots), (segments, index)
            assert sorted(projects(scratch / 'product.slnx')) == sorted(projects(scratch / 'tests-default.slnx')) == roots
            reordered = planned([full, json.dumps(segments[::-1]), '--include-candidate-gate', *part],
                                repository=reversed_manifest)
            assert reordered['test_roots'] == roots, (segments, index)
        assert Counter(actual) == Counter(selection['test_roots']), (segments, Counter(selection['test_roots']) - Counter(actual))
        count = len(expected_parts)
        for part in (f'{count + 1}/{count}', f'1/{count + 1}', f'0/{count}'):
            try:
                with redirect_stderr(io.StringIO()):
                    module.plan(module.argument_parser().parse_args([*options, '--test-part', part]), repository)
            except (SystemExit, ValueError):
                continue
            raise AssertionError(f'Accepted test part {part} of {count} for {segments}')


def check_product_outputs(scratch):
    """Linux x64 product takes the output of every project that one of its steps reads, and builds nothing else."""
    _, repository = planner()
    job = workflow_job((ROOT / '.github/workflows/product-ci.yml').read_text(), 'linux')
    canary = re.search(r'^project=(.+)$', (ROOT / 'scripts/test-native-physics-stage.sh').read_text(), re.M)[1]
    sql = (ROOT / 'scripts/ci-product-sql.sh').read_text()
    steps = {'physics': {canary}, 'determinism': set(re.findall(r'ci-product-test\.sh determinism (\S+)', job))}
    steps |= {suite: set(re.findall(r'KhaozEngine\.\w+\.Tests(?= )', sql.split(f'  {suite})\n', 1)[1].split(';;', 1)[0]))
              for suite in ('sql-catalog', 'sql-accounts', 'sql-server')}
    paths = {Path(root).stem: root for root in repository.graph}
    read = {step: {paths.get(name, name) for name in names} for step, names in steps.items()}
    assert all(read.values()), read
    selected = ['map-doc', 'foundation', 'floating-point', 'accounts', 'server', 'sql-accounts', 'sql-catalog', 'sql-server']
    for segments, expected in (
        (selected, set().union(*read.values())),
        (['map-doc', 'foundation', 'catalog'], {root for root in read['determinism'] if 'Foundation' in root}),
        (['map-doc', 'server', 'sql-catalog', 'sql-server'], read['sql-catalog'] | read['sql-server'] | read['physics']),
        (['map-doc', 'catalog'], set()),
    ):
        output = planned(['false', json.dumps(segments), '--include-candidate-gate', '--solutions', str(scratch)])
        assert set(output['output_roots']) == expected, (segments, output['output_roots'])
        assert set(projects(scratch / 'output.slnx')) == expected, segments
    full = planned(['true', '[]', '--include-candidate-gate'])
    names = load_module('tests_without_a_run', ROOT / 'scripts/tests-without-a-run.py')
    listed = []
    selection = scratch / 'selection.json'
    selection.write_text(json.dumps(full))
    with patch.object(names, 'list_names', lambda roots, *_: listed.extend(roots)), \
            patch.object(sys, 'argv', ['tests-without-a-run.py', 'list', str(selection), str(scratch / 'names')]):
        names.main()
    assert listed and set(listed) | set().union(*read.values()) == set(full['output_roots']), set(listed) ^ set(full['output_roots'])
    assert set(full['output_roots']) <= set(full['build_roots'])


def check_product_test_weights():
    module, repository = planner()
    read_project = runpy.run_path(str(ROOT / 'scripts/world_data_projects.py'))['document']
    for segment, weight in (('map-doc', 0), ('map-doc', 1.5), ('map-doc', True), ('compile-items-benchmark', 30)):
        manifest = {**repository.manifest, segment: {**repository.manifest[segment], 'seconds': weight}}
        try:
            module.audit_inventory(manifest, repository.canonical, repository.outside, read_project)
        except ValueError:
            continue
        raise AssertionError(f'Accepted invalid weight {weight!r} on {segment}')
    manifest = {f'{weight}': {'role': 'test', 'roots': [f'{weight}.csproj'], 'seconds': weight} for weight in (900, 700, 400, 200)}
    weights = module.test_weights(manifest)
    parts = module.partition_tests(weights, weights, module.SECONDS_PER_TEST_PART, module.MAX_TEST_PARTS)
    assert [sum(int(Path(root).stem) for root in part) for part in parts] == [1100, 1100], parts
    projects = [f'{number}.csproj' for number in range(module.MAX_TEST_PARTS + 1)]
    heavy = dict.fromkeys(projects, 2 * module.SECONDS_PER_TEST_PART)
    assert len(module.partition_tests(projects, heavy, module.SECONDS_PER_TEST_PART, module.MAX_TEST_PARTS)) == module.MAX_TEST_PARTS


def check_windows_parts(scratch):
    module, repository = planner()
    included = {entry['roots'][0] for entry in repository.manifest.values()
                if entry['role'] == 'test' and 'windowsExclusion' not in entry}
    full = plan(True, [], scratch)
    parts = full['windows_test_parts']
    assert sorted(included) == sorted(full['windows_test_roots'])
    assert len(full['windows_test_roots']) == sum(map(len, full['windows_test_part_roots']))
    assert plan(False, ['catalog'], scratch)['windows_test_parts'] == []
    assert plan(False, ['foundation'], scratch)['windows_test_parts'] == [1]
    for index in parts:
        selected = planned(['true', '[]', '--solutions', str(scratch / str(index)),
                            '--windows-test-part', f'{index}/{len(parts)}', '--native-covered'])
        expected = set(full['windows_test_part_roots'][index - 1])
        assert set(selected['windows_test_roots']) == expected
        covered = scratch / str(index) / 'windows-covered.slnx'
        assert covered.exists() == bool(expected & repository.native_projects)

    read_project = runpy.run_path(str(ROOT / 'scripts/world_data_projects.py'))['document']

    def respelled(path):
        project = deepcopy(read_project(path))
        for item in project.iter('PackageReference'):
            item.set('Include', item.get('Include', '').lower())
        return project

    for name, replacement, read in (('foundation', None, read_project), ('foundation', None, respelled),
                                    ('catalog', {'reason': '', 'runs': 'Nightly Windows'}, read_project)):
        manifest = dict(repository.manifest)
        project, = manifest[name]['roots']
        if replacement is None:
            del manifest[name]
        else:
            manifest[name] = {**manifest[name], 'windowsExclusion': replacement}
        try:
            module.audit_inventory(manifest, repository.canonical, repository.outside, read)
        except ValueError as error:
            assert project in str(error), error
        else:
            raise AssertionError(f'{project}: accepted missing Windows inventory or reason')


def check_product_archive(scratch):
    """The landing check reports an archive as missing when its keep step ran, so that step needs results to keep."""
    job = workflow_job((ROOT / '.github/workflows/product-ci.yml').read_text(), 'linux')
    look, keep = job.split('        id: results\n', 1)[1].split("      - name: 'Keep test results: product-ci-linux-x64'\n", 1)
    assert "steps.results.outputs.found == 'true'" in keep.splitlines()[0], keep
    script = look.split('        run: ', 1)[1]
    temporary, output = scratch / 'archive', scratch / 'archive-output'
    for results, expected in ((False, ''), (True, 'found=true\n')):
        (temporary / 'product-ci-results' if results else temporary).mkdir(parents=True, exist_ok=True)
        output.write_text('')
        subprocess.run(['bash', '-e', '-c', script], check=True,
                       env={**os.environ, 'RUNNER_TEMP': str(temporary), 'GITHUB_OUTPUT': str(output)})
        assert output.read_text() == expected, (results, output.read_text())


def check_native_managed_archive(scratch):
    tool = runpy.run_path(str(ROOT / 'scripts/metal-test-output.py'))
    build, take = tool['build'], tool['take_managed_output']
    registry = scratch / 'native/ci/managed-tests.txt'
    registry.parent.mkdir(parents=True)
    registry.write_text('Quick.Tests/Quick.Tests.csproj\nLong.Tests/Long.Tests.csproj physics\n')
    scripts = scratch / 'scripts'
    scripts.mkdir()
    for script in ('build-release-tests.sh', 'resolve-release-test-stage.sh'):
        shutil.copyfile(ROOT / 'scripts' / script, scripts / script)
    for name in ('Quick.Tests', 'Long.Tests'):
        folder = scratch / name
        folder.mkdir()
        (folder / f'{name}.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                                               '<TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>')
        (folder / 'Case.cs').write_text('public class Case {}\n')

    def refused(expected, fault, check, *args):
        try:
            check(*args)
        except expected as error:
            print(f'{fault}: {error}', flush=True)
        else:
            raise AssertionError(f'{fault} let the planted fault pass')

    os.chdir(scratch)
    try:
        with patch.dict(build.__globals__, {'MAC_WORKSPACE': scratch, 'checkout_tree': lambda: b'this tree\n'}), \
                patch.dict(os.environ, {'KhaozNativeStageLater': 'true'}):
            output = scratch / 'output'
            build('native-managed', output)
            for name in ('Quick.Tests', 'Long.Tests'):
                shutil.rmtree(scratch / name / 'bin')
            take(output)
            projects = tool['registered_projects']()
            assert {project.stem for project in projects} == {'Quick.Tests', 'Long.Tests'}
            assert all(tool['test_assembly'](project).is_file() for project in projects)

            archive = output / 'native-managed.tar.zst'
            intact = archive.with_suffix('.saved')
            archive.rename(intact)
            tree = output / 'tree.txt'
            refused(FileNotFoundError, 'Absent native managed archive', take, output)
            tool['archive'](archive, projects[:1])
            refused(ValueError, 'Missing physics project in the native managed archive', take, output)
            intact.replace(archive)
            tree.write_text('another tree\n')
            refused(ValueError, 'Native managed archive of another tree', take, output)
            tree.write_text('this tree\n')
            linux_library = tool['test_assembly'](projects[0]).with_name('libkhaoz_native.so')
            linux_library.touch()
            archive.unlink()
            tool['archive'](archive, projects)
            refused(ValueError, 'Native managed archive includes a Linux stage library', take, output)

            (scratch / 'Long.Tests/Case.cs').write_text('#error NativeManagedCompileFault\n')
            broken = scratch / 'broken'
            refused(subprocess.CalledProcessError, 'Native managed compile error', build, 'native-managed', broken)
            assert not tuple(broken.iterdir()), 'a failed compiler published output'
    finally:
        os.chdir(ROOT)


def check_native_managed_staging(scratch):
    """Every registered project takes the library on a Mac that restored and built nothing."""
    path = ROOT / 'native/scripts/managed_test_output.py'
    with patch.object(sys, 'path', [str(path.parent), *sys.path]):
        helper = runpy.run_path(str(path))
    library = scratch / 'lib' / helper['LIBRARIES'][helper['MAC_RID']]
    library.parent.mkdir()
    library.write_bytes(b'this library')
    properties = [f'-property:KhaozNativeLibPath={library.parent}', f'-property:MSBuildProjectExtensionsPath={scratch}/obj/']

    def stage(project):
        output = scratch / Path(project).stem
        output.mkdir()
        helper['stage_test_output'](project, output / 'Tests.dll', properties, 'physics', helper['sha256'](library),
                                    root=ROOT, environment=os.environ)

    with ThreadPoolExecutor(3) as pool:
        list(pool.map(stage, helper['managed_projects'](ROOT)))


def check_native_builds(matcher, rules, manifest, scratch):
    native_base = head_commit()
    for path, expected, expect_native in (
        ('KhaozEngine.Render.Tests/Gpu/TexturedGoldenVulkanRun.cs', True, False),
        ('KhaozEngine.Gpu/Source.cs', True, True),
        ('KhaozEngine.Gpu.Vulkan/Source.cs', True, True),
        ('tools/KhaozEngine.ShaderBuild/Source.cs', True, True),
        ('KhaozEngine.Audio/Source.cs', True, True),
    ):
        affected_full, tokens, _ = matcher.select(rules, [path])
        result = plan(affected_full, tokens, scratch, native_base)
        assert result['candidate'] == expected, (path, result)
        assert result['native'] == expect_native, (path, result)
        candidate_project, = manifest['compile-vulkan-candidate-tests']['roots']
        assert (candidate_project in result['build_roots']) == expected, (path, result)
    assert plan(False, ['render'], scratch)['native']

    _, tokens, _ = matcher.select(rules, ['KhaozEngine.Native.Tests/NativeLoaderTests.cs'])
    assert plan(False, tokens, scratch)['native']
    for path in (
        'KhaozEngine.Render2D/ImageRgba.cs',
        'KhaozEngine.TestSupport.Native/NativeAttributes.cs',
        'native/src/image/visual_decode.cpp',
    ):
        full, tokens, _ = matcher.select(rules, [path])
        assert not full and 'render' in tokens, path
        assert plan(False, tokens, scratch)['native'], path


CHECKS = []


def run_check(index):
    with tempfile.TemporaryDirectory() as scratch:
        CHECKS[index](Path(scratch))


def run_side_by_side(checks):
    """Run the checks in forks of this process, which keep its one reading of the repository."""
    CHECKS.extend(checks)
    with ProcessPoolExecutor(6, mp_context=multiprocessing.get_context('fork')) as pool:
        for _ in pool.map(run_check, range(len(checks))):
            pass


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--matcher', required=True, type=Path)
    parser.add_argument('--replay', action='store_true')
    parser.add_argument('--candidate-scope-only', action='store_true')
    parser.add_argument('--pr-physics-only', choices=('routes', 'load'))
    args = parser.parse_args()
    if args.pr_physics_only:
        with tempfile.TemporaryDirectory() as directory:
            if args.pr_physics_only == 'routes':
                check_pr_physics_routes()
            else:
                check_physics_load_attestation(Path(directory))
        return
    matcher = load_matcher(args.matcher.resolve())
    rules = matcher.parse_rules((ROOT / '.github/ci-scope.txt').read_text())
    assert not rules.error, rules.error
    if args.candidate_scope_only:
        with tempfile.TemporaryDirectory() as directory:
            check_test_stage_routing(matcher, rules, Path(directory))
            check_candidate_native_plans(matcher, rules, Path(directory))
        return
    manifest = json.loads((ROOT / '.github/ci-projects.json').read_text())
    assert set(rules.segments) == set(manifest)
    check_tooling_and_census_routes(matcher, rules)
    check_resolver_checkout_history()
    check_native_reference_growth(matcher, rules, manifest)
    check_secret_scan()
    check_native_gpu_verdict()
    check_joined_mac_job()
    check_split_job_verdict()
    jobs = Document('product-ci.yml', (ROOT / '.github/workflows/product-ci.yml').read_text()).read()['jobs']
    check_unbuilt_native_consumers(matcher, jobs)
    check_product_test_output(matcher, jobs)
    check_split_calls(matcher, jobs)
    check_linux_check_jobs()
    check_product_test_weights()
    check_headless_tooling()

    for path in ('README.md', 'docs/CONTRIBUTOR-RULES.md'):
        assert matcher.select(rules, [path])[:2] == (False, []), path
    for path in ('KhaozEngine.App/KhaozEngine.App.csproj', 'KhaozEngine.Render.Tests/Gpu/FakeGpuDevice.cs',
                 'docs/examples/EquipmentCoverageConsumer.cs', 'UnknownProject/source.cs',
                 'khaozengine.audio/Source.cs', 'scripts/gpu-test-shards.py', 'scripts/gpu-shard-build.sh'):
        assert matcher.select(rules, [path])[0], path
    assert matcher.select(rules, ['KhaozEngine.Audio/Source.cs'])[0:2] != (True, sorted(rules.segments))
    assert 'audio' in matcher.select(rules, ['KhaozEngine.Audio/Source.cs'])[1]
    assert matcher.decide('pull_request', {}, 'branch', None, '', None, None, None).full

    canonical = projects(ROOT / 'KhaozEngine.slnx')
    planner()
    run_side_by_side([
        lambda scratch: check_merge_group_reuse(scratch),
        lambda scratch: check_solutions(matcher, rules, manifest, canonical, scratch),
        check_product_test_parts,
        check_windows_parts,
        check_product_outputs,
        check_product_archive,
        check_native_managed_archive,
        check_native_managed_staging,
        lambda scratch: check_native_builds(matcher, rules, manifest, scratch),
        lambda scratch: check_solution_destination_alias(scratch),
        lambda scratch: check_gpu_scope(matcher, rules, manifest, set(canonical), scratch),
        lambda scratch: check_metal_test_output(matcher, scratch),
        check_metal_reused_archive,
        lambda scratch: check_native_call_sites(matcher, rules, manifest, scratch),
        lambda scratch: check_registered_native_roots(scratch),
        lambda scratch: check_test_stage_routing(matcher, rules, scratch),
        lambda scratch: check_pr_physics_routes(),
        lambda scratch: check_physics_load_attestation(scratch),
        lambda scratch: check_candidate_native_plans(matcher, rules, scratch),
        lambda scratch: check_merge_group_refusal('stage miss', FULL_ROUTES, {'retained': 'no'}, scratch),
        lambda scratch: check_merge_group_refusal('route disagreement', ['gpu'], {}, scratch),
        lambda scratch: check_merge_group_refusal('no vouching run', None, {}, scratch),
        lambda scratch: check_merge_group_refusal('pull request', FULL_ROUTES, {'event_name': 'pull_request'}, scratch),
        lambda scratch: check_partial_merge_group_reuse(scratch),
        check_ready_build,
        lambda scratch: check_merge_group_jobs(scratch),
    ])

    if args.replay:
        paths = subprocess.check_output(['git', 'ls-files', '-z'], cwd=ROOT).decode().split('\0')
        totals = {'full': 0, 'selected': 0, 'ignored': 0}
        for path in filter(None, paths):
            full, segments, _ = matcher.select(rules, [path])
            assert set(segments) <= set(manifest), path
            totals['full' if full else 'selected' if segments else 'ignored'] += 1
        print('Tracked scope replay:', totals)
    print('Product CI scope and solution inventory passed')


if __name__ == '__main__':
    main()
