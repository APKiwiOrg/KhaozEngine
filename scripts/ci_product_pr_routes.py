"""Route Product CI pull request calls and their current or retained stages."""

import fnmatch
import json
from pathlib import Path
import runpy

GPU_SEGMENTS = {'map-editor', 'render', 'tile-edit', 'world-map-gui'}
PRODUCT_HOLD = 'ci/product-only'
GPU_HOLD = 'ci/gpu-by-dispatch'
# GitHub reports the literal display name of a skipped matrix before expansion.
FULL_PR_NON_TEST_SKIPS = (
    'prior-verdict', 'Prior verdict', 'Terrain format / Scope',
    'GPU / Build: Linux x64 native stage', 'GPU / Build: macOS ARM64 native stage',
    'GPU / Build: Windows x64 native stage', 'GPU / Verify native stage for the Metal candidate',
    'GPU / Vulkan sync workflow',
    'GPU / ${{ matrix.os }} / ${{ matrix.backend }}${{ matrix.providerSuffix }} / full suite',
)


def full_pr_verdict(full, event, labels):
    return full and event != 'unlabeled' and not {PRODUCT_HOLD, GPU_HOLD}.intersection(labels)


def select(full, segments, paths, event, labels, removed):
    segments = set(segments)
    full_verdict = full_pr_verdict(full, event, labels)
    watched = runpy.run_path(str(Path(__file__).with_name('renderer-tooling-selection.py')))['watched_paths']

    def affected(suites):
        return full_verdict or paths is None or any(fnmatch.fnmatchcase(path, pattern)
                                                    for suite in suites for pattern in watched(suite) for path in paths)

    def route(holds, in_scope):
        held = next((label for label in holds if label in labels), None)
        if held:
            return f'held by {held}'
        if event == 'unlabeled' and removed not in holds:
            return 'label removal did not release this lane'
        return 'selected' if in_scope else 'outside changed path scope'

    return {
        'gpu': route((PRODUCT_HOLD, GPU_HOLD), full or bool(segments & GPU_SEGMENTS)),
        'terrain': route((PRODUCT_HOLD,), full or 'tile-world-physics' in segments),
        'nav': route((PRODUCT_HOLD,), affected(('nav',))),
        'tooling': route((PRODUCT_HOLD,), affected(('renderer', 'items', 'coverage', 'physics-trace'))),
    }


def plan_routes(full, segments, event_path, paths):
    event = json.loads(event_path.read_text())
    labels = {label['name'] for label in event['pull_request']['labels']}
    reasons = select(full, segments, paths, event['action'], labels, (event.get('label') or {}).get('name', ''))
    routes = {name: reason == 'selected' for name, reason in reasons.items()}
    rids = (['linux-x64', 'osx-arm64', 'win-x64'] if routes['gpu'] or routes['terrain']
            else ['linux-x64'] if routes['nav'] else [])
    return routes, reasons, rids, event['action'] != 'unlabeled', full_pr_verdict(full, event['action'], labels)
