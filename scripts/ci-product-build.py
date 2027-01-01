#!/usr/bin/env python3
"""Select and audit Product CI roots, and write temporary build and test solutions."""
import argparse
import json
import os
from pathlib import Path
import posixpath
import re
import runpy
import subprocess
from typing import Callable, NamedTuple
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
SOLUTION = ROOT / 'KhaozEngine.slnx'
OVERLAYS = {
    'sql-accounts': ('accounts',),
    'sql-catalog': ('server',),
    'sql-server': ('server',),
    'water-kernel': ('tile-world-physics', 'tile-world-physics-floating-point'),
}
# Their results rest on floating point, so a pull request also runs them on a second processor architecture.
ARM64_SEGMENTS = ('map-doc-physics', 'movement', 'tile-world-physics', 'world-data')
PHYSICS_ADAPTER = 'KhaozEngine.Physics.Jolt/KhaozEngine.Physics.Jolt.csproj'
PHYSICS_CANARY = 'KhaozEngine.Physics.Jolt.Tests/KhaozEngine.Physics.Jolt.Tests.csproj'
SHADER_BUILD = 'tools/KhaozEngine.ShaderBuild/KhaozEngine.ShaderBuild.csproj'
SECONDS_PER_TEST_PART = 1200
MAX_TEST_PARTS = 5
WINDOWS_SECONDS_PER_TEST_PART = SECONDS_PER_TEST_PART * 2 // 3
MAX_WINDOWS_TEST_PARTS = 3
PHYSICS_ABI_SCOPE_AREAS = ('core', 'checkpoint', 'dynamics', 'shapes', 'world', 'worldmath', 'worldstore')
PHYSICS_RUNTIME_GLOBS = {
    'native/src/abi/**', 'native/src/physics/**', 'native/include/khaoz/khaoz_native.h',
    'native/include/khaoz/khaoz_abi_version.h',
    *(f'native/include/khaoz/khaoz_{area}.h' for area in PHYSICS_ABI_SCOPE_AREAS),
    *(f'native/exports/{area}.txt' for area in PHYSICS_ABI_SCOPE_AREAS),
    *(f'native/managed/KhaozNative.{area.title()}.g.cs' for area in PHYSICS_ABI_SCOPE_AREAS),
}


class Repository(NamedTuple):
    manifest: dict
    graph: dict
    canonical: set
    outside: set
    native_projects: set
    test_projects: Callable


def uses_physics(graph, roots):
    return PHYSICS_ADAPTER in closure(graph, roots)


def closure(graph, projects):
    reached = set()
    pending = list(projects)
    while pending:
        project = pending.pop()
        if project not in reached:
            reached.add(project)
            pending.extend(graph[project])
    return reached


def audit_inventory(manifest, canonical, outside, read_project):
    graph = {}
    tests = set()
    for project in sorted(canonical | outside):
        document = read_project(ROOT / project)
        folder = posixpath.dirname(project)
        graph[project] = {posixpath.normpath(posixpath.join(folder, item.attrib['Include'].replace('\\', '/')))
                          for item in document.iter('ProjectReference') if 'Include' in item.attrib}
        if (
            any(item.attrib.get('Include', '').casefold() == 'microsoft.net.test.sdk' for item in document.iter('PackageReference'))
            or any((item.text or '').strip().casefold() == 'true' for item in document.iter('IsTestProject'))
        ):
            tests.add(project)
    for project, dependencies in graph.items():
        missing = dependencies - graph.keys()
        if missing:
            raise ValueError(f'{project} references projects missing from the inventory: {sorted(missing)}')

    for segment, entry in manifest.items():
        if not isinstance(entry, dict) or not isinstance(entry.get('roots'), list) or not all(
            isinstance(root, str) for root in entry['roots']
        ):
            raise ValueError(f'{segment} must list its project paths')
        roots = entry['roots']
        expected_role = (
            'overlay' if segment in OVERLAYS else 'tooling' if segment == 'tooling'
            else 'compile' if segment.startswith('compile-') else 'test'
        )
        expected_count = len(OVERLAYS.get(segment, ())) if expected_role in ('overlay', 'tooling') else 1
        if entry.get('role') != expected_role or len(roots) != expected_count:
            raise ValueError(f'{segment} must have role {expected_role} and {expected_count} roots')
        for key, eligible in (('seconds', expected_role == 'test'), ('windowsSeconds', len(roots) == 1 and roots[0] in tests)):
            if key in entry and (not eligible or type(entry[key]) is not int or entry[key] < 1):
                raise ValueError(f'{segment}: {key} must be a positive whole number on a test segment')
        if 'windowsExclusion' in entry:
            if len(roots) != 1 or roots[0] not in tests or expected_role not in ('test', 'compile'):
                raise ValueError(f'{segment}: Windows exclusion must name an existing managed test project')
            exclusion = entry['windowsExclusion']
            if not isinstance(exclusion, dict) or any(
                not isinstance(exclusion.get(key), str) or not exclusion[key].strip()
                for key in ('reason', 'runs')
            ):
                raise ValueError(f'{roots[0]}: Windows exclusion needs a reason and where the tests run')
    windows_inventory = {entry['roots'][0] for entry in manifest.values() if entry['role'] == 'test'
                         or entry['role'] == 'compile' and 'windowsExclusion' in entry}
    if missing := tests - windows_inventory:
        raise ValueError(f'Managed test projects missing Windows coverage: {sorted(missing)}. '
                         'Add a test segment or list a Windows exclusion with a reason and where the tests run.')
    solution_tests = canonical & tests
    for role, expected in (('test', solution_tests), ('compile', outside | (canonical - closure(graph, solution_tests)))):
        actual = [entry['roots'][0] for entry in manifest.values() if entry['role'] == role]
        if len(set(actual)) != len(actual):
            raise ValueError(f'Duplicate {role} roots: {sorted(root for root in set(actual) if actual.count(root) > 1)}')
        if expected != set(actual):
            raise ValueError(f'{role} inventory differs: missing {sorted(expected - set(actual))}, '
                             f'unexpected {sorted(set(actual) - expected)}')
    for overlay, segments in OVERLAYS.items():
        expected = [root for segment in segments for root in manifest[segment]['roots']]
        if overlay not in manifest or manifest[overlay]['roots'] != expected:
            raise ValueError(f'{overlay} must use {expected}')
    if 'tooling' not in manifest:
        raise ValueError('The tooling segment is missing')
    return graph


def audit_rules(manifest, graph, full):
    # Only project-directory rows are generated by the reference graph. Keep the manually audited
    # full and ignore overrides and the tooling row independent of that graph.
    path = ROOT / '.github/ci-scope.txt'
    if not path.is_file() and full:
        return False
    rows = {}
    reserved = {'full', 'ignore'}
    for line in path.read_text().splitlines():
        line = line.strip()
        if not line or line.startswith('#'):
            continue
        name, separator, patterns = line.partition(':')
        name, globs = name.strip(), patterns.split()
        if (not separator or not globs or not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]*', name)
                or (name.lower() in reserved and name not in reserved)
                or any(glob.startswith('/') or glob.endswith('/') or '//' in glob for glob in globs)):
            if full:
                return False
            raise ValueError('Invalid scope rules on a partial run')
        if name not in reserved:
            rows.setdefault(name, set()).update(globs)
    if rows.keys() != manifest.keys():
        raise ValueError(f'Scope and inventory segments differ: {sorted(rows.keys() ^ manifest.keys())}')
    for segment, entry in manifest.items():
        if entry['role'] == 'tooling':
            continue
        expected = {f'{posixpath.dirname(path)}/**' for path in closure(graph, entry['roots'])}
        if entry['role'] in ('test', 'overlay') and 'native/**' not in expected and uses_physics(graph, entry['roots']):
            expected |= PHYSICS_RUNTIME_GLOBS
        if rows[segment] != expected:
            raise ValueError(f'{segment} scope differs from its references: '
                             f'add {sorted(expected - rows[segment])}, remove {sorted(rows[segment] - expected)}')
    return True


def write_solution(path, selected):
    tree = ET.parse(SOLUTION)
    directory = path.parent.resolve()
    pending = set(selected)
    for parent in list(tree.iter()):
        for project in parent.findall('Project'):
            source = project.attrib['Path'].replace('\\', '/')
            if source not in pending:
                parent.remove(project)
                continue
            project.set('Path', Path(os.path.relpath(ROOT / source, directory)).as_posix())
            pending.remove(source)
    for source in sorted(pending):
        ET.SubElement(tree.getroot(), 'Project', {'Path': Path(os.path.relpath(ROOT / source, directory)).as_posix()})
    ET.indent(tree, space='  ')
    tree.write(path, encoding='utf-8')


def git_lines(*arguments):
    result = subprocess.run(['git', *arguments], cwd=ROOT, capture_output=True, text=True)
    return result.stdout.splitlines() if result.returncode == 0 else []


def changed_paths(base):
    if not base or not re.fullmatch(r'[0-9a-f]{40}', base):
        return None
    result = subprocess.run(['git', 'diff', '--name-only', '--no-renames', '-z', base, 'HEAD'],
                            cwd=ROOT, capture_output=True)
    return [os.fsdecode(path) for path in result.stdout.split(b'\0') if path] if result.returncode == 0 else None


def push_comparison_base(reason):
    # The pinned scope action exposes the passing baseline as a seven-character abbreviation.
    match = re.fullmatch(
        r'[0-9]+ files? changed since the last passing run \(([0-9a-f]{7})\)\. (?:Segments: .+|No segment affected)',
        reason,
    )
    if not match:
        return None
    commits = git_lines('rev-parse', f'--disambiguate={match[1]}')
    if len(commits) != 1:
        return None
    base, = commits
    return base if git_lines('merge-base', base, 'HEAD') == [base] else None


def native_comparison_base(pull_request_base, event, push_base):
    if event == 'push':
        return push_base
    if not re.fullmatch(r'[0-9a-f]{40}', pull_request_base):
        return None
    bases = git_lines('merge-base', '--all', pull_request_base, 'HEAD')
    if event == 'merge_group':
        return pull_request_base if bases == [pull_request_base] else None
    return bases[0] if len(bases) == 1 else None


def can_reuse_render_native_stage(pull_request_base, event, push_base, registered_render_roots):
    base = native_comparison_base(pull_request_base, event, push_base)
    if base is None:
        return False
    routes = runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))
    if routes['needs_windows_window_life'](changed_paths(base)):
        return False
    trees = git_lines('rev-parse', '--verify', f'{base}:native')
    if not trees or trees != git_lines('rev-parse', '--verify', 'HEAD:native'):
        return False
    directories = sorted(posixpath.dirname(project) for project in registered_render_roots)
    if not directories:
        return True
    scene_paths = [f':(exclude,glob){directory}/Gpu/**' for directory in directories]
    comparison = subprocess.run(['git', 'diff', '--quiet', base, 'HEAD', '--', *directories, *scene_paths],
                                cwd=ROOT, capture_output=True)
    return comparison.returncode == 0


def registered_native_projects(graph, root=ROOT):
    managed_projects = runpy.run_path(str(ROOT / 'native/scripts/run-managed-tests.py'))['managed_projects']
    registered = set(managed_projects(root))
    if unknown := registered - graph.keys():
        raise ValueError(f'Registered native test projects missing from the inventory: {sorted(unknown)}')
    return registered | {project for project in graph if project.startswith('native/')}


def read_repository():
    """Read and audit every project file and registry a plan needs."""
    manifest = json.loads((ROOT / '.github/ci-projects.json').read_text())
    canonical = {item.attrib['Path'].replace('\\', '/') for item in ET.parse(SOLUTION).iter('Project')}
    outside = set(runpy.run_path(str(ROOT / 'scripts/outside-solution-projects.py'))['outside'](ROOT))
    world_data = runpy.run_path(str(ROOT / 'scripts/world_data_projects.py'))
    graph = audit_inventory(manifest, canonical, outside, world_data['document'])
    return Repository(manifest, graph, canonical, outside, registered_native_projects(graph), world_data['test_projects'])


def write_test_solutions(folder, name, roots, covered):
    """Write the roots whose native tests run in other jobs of this run apart from the rest."""
    for suffix, selected in (('default', set(roots) - covered), ('covered', set(roots) & covered)):
        if selected:
            write_solution(folder / f'{name}-{suffix}.slnx', selected)


def partition_tests(tests, weights, seconds_per_part, max_parts):
    seconds = sum(weights[root] for root in tests)
    count = min(max_parts, len(tests), (seconds + seconds_per_part - 1) // seconds_per_part)
    parts = [[] for _ in range(count)]
    loads = [0] * count
    for root in sorted(tests, key=lambda path: (-weights[path], path)):
        index = min(range(count), key=loads.__getitem__)
        parts[index].append(root)
        loads[index] += weights[root]
    return parts


def part_numbers(parts):
    return list(range(1, len(parts) + 1))


def test_weights(manifest, *, windows=False):
    return {entry['roots'][0]: entry.get('windowsSeconds' if windows else 'seconds', entry.get('seconds', 30))
            for entry in manifest.values() if entry['role'] == 'test'
            and not (windows and 'windowsExclusion' in entry)}


def windows_test_parts(tests, manifest):
    weights = test_weights(manifest, windows=True)
    return partition_tests(set(tests) & weights.keys(), weights, WINDOWS_SECONDS_PER_TEST_PART, MAX_WINDOWS_TEST_PARTS)


def full_windows_test_projects():
    manifest = json.loads((ROOT / '.github/ci-projects.json').read_text())
    return sorted(test_weights(manifest, windows=True))


def full_windows_test_parts():
    manifest = json.loads((ROOT / '.github/ci-projects.json').read_text())
    return part_numbers(windows_test_parts(test_weights(manifest, windows=True), manifest))


def full_test_parts():
    """The numbers of the test parts of a run that selects every test project."""
    manifest = json.loads((ROOT / '.github/ci-projects.json').read_text())
    weights = test_weights(manifest)
    return part_numbers(partition_tests(weights, weights, SECONDS_PER_TEST_PART, MAX_TEST_PARTS))


def product_outputs(full, tests, outside, overlays, manifest):
    """The projects whose compiled output the steps of Linux x64 product read after its build."""
    if full:
        # scripts/tests-without-a-run.py lists the test names of all of these.
        return sorted({*tests, *(root for root in outside if root.endswith('.Tests.csproj'))})
    steps = {PHYSICS_CANARY, *manifest['foundation']['roots'], *manifest['floating-point']['roots']}
    return sorted(steps.intersection(tests).union(
        *(manifest[name]['roots'] for name in overlays if name.startswith('sql-'))))


def test_part(text):
    match = re.fullmatch(r'([1-9][0-9]*)/([1-9][0-9]*)', text)
    if not match:
        raise argparse.ArgumentTypeError(f'expected INDEX/TOTAL, got {text!r}')
    return int(match[1]), int(match[2])


def plan(args, repository):
    """Select the roots, stages and routes of one run, and write its solutions when asked to."""
    manifest, graph, canonical, outside, native_projects, test_projects = repository
    full = args.full == 'true'
    segments = json.loads(args.segments)
    if not isinstance(segments, list) or not all(isinstance(name, str) for name in segments):
        raise ValueError('ci-scope segments must be an array of strings')
    if not full and set(segments) - manifest.keys():
        raise ValueError(f'Unknown scope segments: {sorted(set(segments) - manifest.keys())}')
    valid_rules = audit_rules(manifest, graph, full)
    push_base = push_comparison_base(args.scope_reason) if args.scope_event == 'push' else None
    reuse = valid_rules and (args.tested_tree == 'true' or
                             (push_base is not None and git_lines('rev-parse', 'HEAD') == [push_base]))
    selected = manifest if full else set(segments)
    tests = sorted({root for name in selected if manifest[name]['role'] == 'test'
                    for root in manifest[name]['roots']})
    build = sorted(canonical | outside if full else {root for name in selected for root in manifest[name]['roots']})
    overlays = sorted(set(selected) & OVERLAYS.keys())
    physics_rids = []
    if uses_physics(graph, set(tests) | {root for name in overlays for root in manifest[name]['roots']}):
        physics_rids.append('linux-x64')
    arm64_tests = sorted({root for name in ARM64_SEGMENTS for root in manifest[name]['roots']}.intersection(tests))
    arm64 = bool(arm64_tests) or 'water-kernel' in overlays
    candidate, = manifest['compile-vulkan-candidate-tests']['roots']
    render_roots = set(manifest['render']['roots'])
    native_selected = bool((native_projects - render_roots).intersection(build) or candidate in build)
    render = 'render' in selected
    candidate_gate = full or native_selected or render
    native_build = full or native_selected or (render and not can_reuse_render_native_stage(
        args.native_base, args.scope_event, push_base, render_roots & native_projects,
    ))
    if args.include_candidate_gate and candidate_gate:
        build = sorted(set(build) | {candidate} | render_roots)
    if args.include_candidate_gate and physics_rids:
        build = sorted(set(build) | {PHYSICS_CANARY})
        tests = sorted(set(tests) | {PHYSICS_CANARY})
    parts = partition_tests(tests, test_weights(manifest), SECONDS_PER_TEST_PART, MAX_TEST_PARTS)
    windows_parts = windows_test_parts(tests, manifest)
    windows_roots = [root for part in windows_parts for root in part]
    windows_world_data = bool(test_projects([ROOT / root for root in windows_roots]))
    windows_stage = (windows_world_data or uses_physics(graph, windows_roots)
                     or bool(set(windows_roots) & native_projects)
                     or bool(test_projects([ROOT / root for root in windows_roots], render=True)))
    outputs = product_outputs(full, tests, outside.intersection(build), overlays, manifest)
    if args.test_part:
        index, total = args.test_part
        if total != len(parts) or index > total:
            raise ValueError(f'Expected one of {len(parts)} test parts, got part {index} of {total}')
        tests = build = outputs = sorted(parts[index - 1])
        physics_rids = ['linux-x64'] if uses_physics(graph, tests) else []
        arm64_tests, arm64 = [], False
    build_paths = [ROOT / root for root in build]
    world_data_tests = [project.relative_to(ROOT).as_posix() for project in test_projects(build_paths)]
    needs_linux_stage = world_data_tests or test_projects(build_paths, render=True)
    native_test_rids = sorted(set(physics_rids) | ({'linux-x64'} if needs_linux_stage else set())
                              | ({'linux-arm64'} if arm64 else set()))
    if args.solutions:
        args.solutions.mkdir(parents=True, exist_ok=True)
        covered = native_projects if args.native_covered else set()
        write_solution(args.solutions / 'product.slnx', build)
        write_test_solutions(args.solutions, 'tests', tests, covered)
        write_solution(args.solutions / 'output.slnx', outputs)
        water = [*manifest['water-kernel']['roots'], PHYSICS_CANARY]
        write_solution(args.solutions / 'water.slnx', water)
        write_solution(args.solutions / 'arm64-build.slnx', {*water, *arm64_tests})
        write_test_solutions(args.solutions, 'arm64-tests', arm64_tests, covered)
        selected_windows = set(windows_roots)
        if windows_part := getattr(args, 'windows_test_part', None):
            index, total = windows_part
            if total != len(windows_parts) or index > total:
                raise ValueError(f'Expected one of {len(windows_parts)} Windows test parts, got part {index} of {total}')
            selected_windows = set(windows_parts[index - 1])
            write_test_solutions(args.solutions, 'windows', selected_windows, covered)
        write_solution(args.solutions / 'windows-build.slnx', selected_windows)
        windows_roots = sorted(selected_windows)
    routes, reasons, pr_rids, ordinary, pr_full, pr_full_skips, pr_suites = {}, {}, [], True, False, (), []
    tooling_rids = []
    if not reuse and (args.pr_event_file or args.scope_event == 'push'):
        route_planner = runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))
        path_base = push_base if args.scope_event == 'push' else args.native_base
        routes, reasons, pr_rids, ordinary, pr_full, pr_suites = route_planner['plan_routes'](
            full, selected, args.pr_event_file, changed_paths(path_base),
        )
        tooling_rids = route_planner['tooling_stage_rids'](pr_suites)
        if pr_full:
            pr_full_skips = route_planner['full_non_test_skips'](args.scope_event)
    return {'build_roots': build, 'test_roots': tests, 'test_parts': part_numbers(parts),
            'windows_test_parts': part_numbers(windows_parts), 'windows_test_roots': windows_roots,
            'arm64_test_roots': arm64_tests,
            'windows_test_part_roots': [sorted(part) for part in windows_parts],
            'windows_stage': windows_stage, 'windows_world_data': windows_world_data,
            'test_part_roots': [sorted(part) for part in parts], 'output_roots': outputs,
            'shader_build': bool(args.test_part) and SHADER_BUILD in closure(graph, tests),
            'outside_roots': sorted(outside.intersection(build)), 'overlays': overlays,
            'valid_rules': valid_rules, 'reuse': reuse, 'native': ordinary and native_build,
            'candidate': ordinary and candidate_gate, 'physics_rids': physics_rids if ordinary else [],
            'native_test_rids': native_test_rids if ordinary else [],
            'world_data_tests': world_data_tests if ordinary else [],
            'pr_routes': routes, 'pr_reasons': reasons, 'pr_physics_rids': pr_rids, 'pr_tooling_rids': tooling_rids,
            'pr_full': pr_full, 'pr_full_skips': pr_full_skips, 'pr_tooling_suites': pr_suites}


def argument_parser():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('full', choices=('true', 'false'))
    parser.add_argument('segments', help='JSON array emitted by ci-scope')
    parser.add_argument('--solutions', type=Path, help='Write solutions into this directory')
    parts = parser.add_mutually_exclusive_group()
    parts.add_argument('--test-part', type=test_part, metavar='INDEX/TOTAL',
                       help='Build and test only this part of the selected test roots')
    parts.add_argument('--windows-test-part', type=test_part, metavar='INDEX/TOTAL',
                       help='Write the Windows Release build and test solutions for this part')
    parser.add_argument('--native-covered', action='store_true',
                        help='Write the projects whose native tests run in the native jobs of this run into solutions of their own')
    parser.add_argument('--include-candidate-gate', action='store_true',
                        help='Include extra build roots for the Product CI Vulkan candidate gate')
    parser.add_argument('--native-base', default='', help='Pull request or merge group base for native stage reuse')
    parser.add_argument('--scope-event', default='', help='Event passed to the pinned scope action')
    parser.add_argument('--scope-reason', default='', help='Reason emitted by the pinned scope action')
    parser.add_argument('--tested-tree', choices=('true', 'false'), default='false',
                        help='Whether a trusted full run tested this tree')
    parser.add_argument('--pr-event-file', type=Path, help='Select the pull request or merge group calls')
    return parser


def main():
    parser = argument_parser()
    args = parser.parse_args()
    try:
        print(json.dumps(plan(args, read_repository())))
    except (KeyError, OSError, TypeError, ValueError, ET.ParseError) as error:
        parser.error(str(error))


if __name__ == '__main__':
    main()
