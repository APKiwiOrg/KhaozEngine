"""Route Product CI change validation calls and their native stages."""

import json
from pathlib import Path
import runpy
import sys

GPU_SEGMENTS = {'map-editor', 'render', 'tile-edit', 'world-map-gui'}
WINDOW_LIFE_INPUTS = (
    'KhaozEngine.Windowing/', 'KhaozEngine.Platform/', 'KhaozEngine.Gpu.Vulkan/', 'KhaozEngine.Gpu/',
    'KhaozEngine.Render.Tests/Windowing/',
)


def needs_windows_window_life(paths):
    return paths is None or any(path.startswith(WINDOW_LIFE_INPUTS) for path in paths)


PRODUCT_HOLD = 'ci/product-only'
GPU_HOLD = 'ci/gpu-by-dispatch'
DESKTOP_PACKED_WINDOW_JOBS = {
    'linux-x64': ('ubuntu-26.04', ('linux-x64-x11', 'linux-x64-wayland')),
    'linux-arm64': ('ubuntu-26.04-arm', ('linux-arm64-x11', 'linux-arm64-wayland')),
    'win-x64': ('windows-2025', ('win32-lavapipe', 'win32-swiftshader')),
    'osx-arm64': ('macos-26', ('cocoa',)),
}
# GitHub reports the literal display name of a skipped matrix before expansion.
GPU_CALLS = ('GPU', 'GPU Metal')
GPU_NON_TEST_SKIPS = (
    'Build: Linux x64 native stage', 'Build: macOS ARM64 native stage',
    'Build: Windows x64 native stage', 'Build: Metal window fixture', 'Build: Metal test output',
    'Verify native stage for the Metal candidate',
    'Vulkan sync workflow', 'vulkan-window-system-probe', 'metal-window-system-probe',
    'vulkan-headless-linux-arm64', 'vulkan-headless-windows', 'metal-packed-macos-15',
    'desktop-packed',
)
UNSHARDED_SUITE_SKIP = '${{ matrix.os }} / ${{ matrix.backend }}${{ matrix.providerSuffix }} / full suite'
NATIVE_RENDERER_RECEIPT_SKIP = '${{ matrix.os }} / ${{ matrix.backend }}-native-renderer / receipt'


def desktop_packed_window_matrix():
    return [{'rid': rid, 'runner': runner, 'profiles': ' '.join(profiles)}
            for rid, (runner, profiles) in DESKTOP_PACKED_WINDOW_JOBS.items()]


def full_non_test_skips(event):
    skips = ['Terrain format / Scope', 'terrain-pr-macos', 'Terrain format macOS',
             *(f'Tooling validation macOS / {suite}' for suite in ('items', 'nav', 'coverage', 'physics-trace'))]
    if event != 'merge_group':
        skips += ['metal-test-output', 'Build: Metal test output']
    if event == 'push':
        skips += ['base-checks', 'Test: against the base']
    for rid in ('linux-x64', 'linux-arm64'):
        skips += [f'native-object-bytes-{rid}', f'Test: native-object-bytes-{rid}']
    for call in GPU_CALLS:
        skips.extend(f'{call} / {job}' for job in GPU_NON_TEST_SKIPS)
        if call == 'GPU' or event != 'merge_group':
            skips.append(f'{call} / {UNSHARDED_SUITE_SKIP}')
        if event in ('pull_request', 'merge_group', 'push'):
            skips.append(f'{call} / {NATIVE_RENDERER_RECEIPT_SKIP}')
    return skips


def full_pr_verdict(full, event, labels):
    return full and event != 'unlabeled' and not {PRODUCT_HOLD, GPU_HOLD}.intersection(labels)


def select(full, segments, paths, event, labels, removed):
    segments = set(segments)
    full_verdict = full_pr_verdict(full, event, labels)
    tooling = runpy.run_path(str(Path(__file__).with_name('renderer-tooling-selection.py')))
    affected = [suite for suite in tooling['TOOLING_SUITES']
                if full_verdict or paths is None or tooling['affected'](suite, paths)]

    def route(holds, in_scope):
        held = next((label for label in holds if label in labels), None)
        if held:
            return f'held by {held}'
        if event == 'unlabeled' and removed not in holds:
            return 'label removal did not release this lane'
        return 'selected' if in_scope else 'outside changed path scope'

    reasons = {
        'gpu': route((PRODUCT_HOLD, GPU_HOLD), full or bool(segments & GPU_SEGMENTS)),
        'terrain': route((PRODUCT_HOLD,), full or 'tile-world-physics' in segments),
        'nav': route((PRODUCT_HOLD,), 'nav' in affected),
        'tooling': route((PRODUCT_HOLD,), any(suite != 'nav' for suite in affected)),
    }
    suites = [suite for suite in affected if reasons['nav' if suite == 'nav' else 'tooling'] == 'selected']
    return reasons, suites


def plan_routes(full, segments, event_path, paths):
    event = json.loads(event_path.read_text()) if event_path else {}
    action = event.get('action', '')
    labels = {label['name'] for label in event['pull_request']['labels']} if 'pull_request' in event else set()
    reasons, suites = select(full, segments, paths, action, labels, (event.get('label') or {}).get('name', ''))
    routes = {name: reason == 'selected' for name, reason in reasons.items()}
    rids = (['linux-x64', 'osx-arm64', 'win-x64'] if routes['gpu'] or routes['terrain']
            else ['linux-x64'] if routes['nav'] else [])
    return routes, reasons, rids, action != 'unlabeled', full_pr_verdict(full, action, labels), suites


def tooling_stage_rids(suites):
    if 'renderer' in suites:
        return ['linux-x64', 'osx-arm64', 'win-x64']
    return ['linux-x64'] if {'coverage', 'items'}.intersection(suites) else []


def group_reuse(plan, vouch):
    """Reduce a merge group plan to the per-landing extras its vouching PR run did not run."""
    routes = sorted(name for name, selected in plan['pr_routes'].items() if selected)
    if plan['reuse'] or vouch.get('routes') != routes:
        return plan
    metal = plan['pr_routes']['gpu']
    tooling = 'renderer' in plan['pr_tooling_suites']
    required = ['test-secrets', 'base-checks', *(['gpu-pr-metal'] if metal else []), *(['tooling-pr-macos'] if tooling else [])]
    return {**plan, 'native': False, 'candidate': False, 'physics_rids': [], 'native_test_rids': [],
            'world_data_tests': [], 'pr_physics_rids': ['osx-arm64'] if metal else [],
            'pr_tooling_rids': ['osx-arm64'] if tooling else [],
            'group_reuse': {key: vouch[key] for key in ('url', 'attempt', 'tree')} | dict(
                metal=metal, tooling=tooling, required=required)}


if __name__ == '__main__':
    if sys.argv[1:2] != ['group-reuse'] or len(sys.argv) != 3:
        sys.exit('usage: ci_product_pr_routes.py group-reuse VOUCH_JSON < PLAN_JSON')
    print(json.dumps(group_reuse(json.load(sys.stdin), json.loads(sys.argv[2]))))
