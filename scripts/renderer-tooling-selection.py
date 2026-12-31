#!/usr/bin/env python3
"""Select free tooling validation, independently of solution-based engine selection."""
import argparse
import fnmatch
import json
import os
import pathlib
import re
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parents[1]
WATCHED = (
    'tools/Renderer.Perf.Tooling.Tests/**', 'tools/Renderer.Perf.Verify/**',
    'tools/Renderer.Perf.Tests/**', 'scripts/renderer-perf-*.ps1',
    'scripts/renderer-tooling-selection.py', 'scripts/tests/renderer-tooling-selection.test.py',
    'scripts/build-release-tests.sh', 'scripts/tests/build-release-tests.test.sh',
    'scripts/resolve-release-test-stage.sh',
    '.github/workflows/gpu-hosted-bench.yml', '.github/workflows/tooling-validation.yml',
    'test-shared/RendererPerfShared.props', 'test-shared/RendererPerfSceneInputs.cs',
    'test-shared/AllocationMeasurement.props', 'test-shared/AllocationRegion.cs',
    'test-shared/AllocationMeasurement.cs', 'test-shared/SerializedReportingTestFramework.cs',
    'test-shared/AllocationIsolationContractTests.cs', 'KhaozEngine.Render.Tests/Assets/Roboto-Regular.ttf',
    '.gitattributes', '.testhealth-baseline',
    '.filesize-baseline', 'Directory.Build.props', 'Directory.Build.targets',
    'Directory.Packages.props', 'nuget.config', 'global.json', '.config/dotnet-tools.json',
    'docs/RENDERER-PERFORMANCE.md', 'docs/CONTRIBUTOR-RULES.md', 'docs/CROSS-PLATFORM.md',
)
PLATFORMS = (
    ('ubuntu-26.04', 'vulkan-native'),
    ('windows-latest', ''),
    ('macos-26', 'metal-native'),
)
WORLD_DATA_STAGE_WATCHED = (
    '.github/actions/physics-test-stage/action.yml',
    'build/StageNativeAssets.targets',
    'build/WorldDataTestStage.targets',
    'KhaozEngine.TestSupport.Native/StageNativeTestAssets.targets',
    'scripts/resolve-release-test-stage.sh',
    'scripts/world_data_projects.py',
    'scripts/resolve-native-stage.py',
    'scripts/github_checkout_log.py',
    'scripts/native_host_stage.py',
    'scripts/native_compile_inputs.py',
    'scripts/gpu_test_library.py',
    'scripts/build-native-host-windows.ps1',
    'native/areas.txt',
    'native/exports/**',
    'native/CMakeLists.txt',
    'native/CMakePresets.json',
    'native/cmake/**',
    'native/ci/build-recipe.json',
    'native/scripts/build-qualified.py',
    'native/scripts/check-native-abi.py',
    'native/scripts/check-native-abi-bump.py',
    'native/scripts/check-checkpoint-reads.py',
    'native/scripts/checkpoint_commands.py',
    'native/scripts/checkpoint_includes.py',
    'native/scripts/write_checkpoint_identity.py',
    'native/scripts/native_build_tools.py',
    'native/scripts/native_build_recipe.py',
    'native/scripts/native_binary_identity.py',
    'native/scripts/native_source.py',
    'native/scripts/native_stage.py',
    'native/scripts/native_sub_builds.py',
    'scripts/gpu_suite_stage.py',
    'native/scripts/check-stage.py',
    'native/scripts/compile_commands.py',
    'native/scripts/native_archive.py',
    'native/scripts/native_isa.py',
    'native/scripts/native_notices.py',
    'native/scripts/native_pdb_lines.py',
    'native/scripts/native_pose_object.py',
    'native/scripts/native_separate_tests.py',
    'native/scripts/ninja_qualification.py',
)
ITEMS_WATCHED = (
    *WORLD_DATA_STAGE_WATCHED,
    'tools/Items.Benchmark.Tests/**', 'KhaozEngine.Benchmarks/Items/**',
    'KhaozEngine.Benchmarks/KhaozEngine.Benchmarks.csproj',
    'KhaozEngine.Benchmarks/Baselines/items-*.json',
    'test-shared/ItemsBenchmarkFields.cs', 'test-shared/ItemsBenchmarkFixtureDirectory.cs',
    'KhaozEngine.Server.Tests/AllocSensitiveCollection.cs',
    'scripts/renderer-tooling-selection.py', 'scripts/tests/renderer-tooling-selection.test.py',
    'scripts/build-release-tests.sh', 'scripts/tests/build-release-tests.test.sh',
    '.github/workflows/tooling-validation.yml', '.gitattributes', '.testhealth-baseline',
    '.filesize-baseline', 'Directory.Build.props', 'Directory.Build.targets',
    'Directory.Packages.props', 'nuget.config', 'global.json', '.config/dotnet-tools.json',
)
NAV_WATCHED = (
    *WORLD_DATA_STAGE_WATCHED,
    'tools/NavCapture.Research.Tests/**', 'KhaozEngine.Movement/AssemblyInfo.cs',
    'KhaozEngine.Movement/PhysicsNav*.cs',
    'scripts/renderer-tooling-selection.py', 'scripts/tests/renderer-tooling-selection.test.py',
    'scripts/build-release-tests.sh', 'scripts/tests/build-release-tests.test.sh',
    '.github/workflows/tooling-validation.yml', '.gitattributes', '.testhealth-baseline',
    '.filesize-baseline', 'Directory.Build.props', 'Directory.Build.targets',
    'Directory.Packages.props', 'nuget.config', 'global.json', '.config/dotnet-tools.json',
)
COVERAGE_WATCHED = (
    'tools/Coverage.Verify/**', 'tools/Coverage.Verify.Tests/**',
    'build/FloatUlp.cs', 'build/FloatUlp.targets',
    'KhaozEngine.Render3D/Coverage/**', 'KhaozEngine.Render3D/Scene3D.Coverage*.cs',
    'KhaozEngine.Render3D/Models/GltfLoader*.cs',
    'KhaozEngine.Attachments/EquipmentCoverage*.cs',
    'KhaozEngine.Attachments.Render3D/HostCoverageBinding*.cs',
    'KhaozEngine.Render.Tests/Render3D/CoverageFixture.cs',
    'KhaozEngine.Render.Tests/Gpu/CoverageRecession*.cs',
    'test-shared/SkinnedAttachmentGlbFixture.cs',
    'scripts/gpu-test-shards.py', 'scripts/tests/gpu-test-shards.test.sh',
    'scripts/build-release-tests.sh', 'scripts/tests/build-release-tests.test.sh',
    'scripts/resolve-release-test-stage.sh',
    'scripts/renderer-tooling-selection.py', 'scripts/tests/renderer-tooling-selection.test.py',
    '.github/workflows/tooling-validation.yml', '.github/workflows/cross-platform-gpu.yml',
    '.github/workflows/gpu-vulkan-sync.yml', '.github/workflows/gpu-hosted-bench.yml',
    '.gitattributes', '.testhealth-baseline', '.filesize-baseline',
    'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
    'nuget.config', 'global.json', '.config/dotnet-tools.json',
)


PHYSICS_TRACE_WATCHED = (
    'tools/PhysicsTrace/**', 'tools/PhysicsTrace.Tests/**',
    'KhaozEngine.Physics.Jolt/**', 'KhaozEngine.Physics/**',
    'native/KhaozEngine.Native.csproj', 'native/managed/**',
    'build/StageNativeAssets.targets', 'scripts/renderer-tooling-selection.py',
    'scripts/tests/renderer-tooling-selection.test.py', '.github/workflows/tooling-validation.yml',
    '.gitattributes', '.testhealth-baseline', '.filesize-baseline',
    'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
    'nuget.config', 'global.json', '.config/dotnet-tools.json',
)


TOOLING_SUITES = ('renderer', 'items', 'nav', 'coverage', 'physics-trace')


def watched_paths(suite='renderer'):
    if suite == 'items':
        return ITEMS_WATCHED
    if suite == 'nav':
        return NAV_WATCHED
    if suite == 'coverage':
        return COVERAGE_WATCHED
    if suite == 'physics-trace':
        return PHYSICS_TRACE_WATCHED
    links = ET.parse(ROOT / 'test-shared/RendererPerfShared.props').iter('Compile')
    return (*WATCHED, *(node.attrib['Include'].removeprefix('$(RendererPerfRepositoryRoot)/') for node in links))


def affected(suite, paths):
    return any(fnmatch.fnmatchcase(path, pattern) for pattern in watched_paths(suite) for path in paths)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--event', required=True, choices=('push', 'pull_request', 'workflow_call', 'workflow_dispatch'))
    parser.add_argument('--suite', default='renderer', choices=TOOLING_SUITES)
    parser.add_argument('--ref', required=True, dest='requested')
    parser.add_argument('--trusted-ref', default='')
    parser.add_argument('--changed', action='append', default=[])
    parser.add_argument('--changed-file', type=pathlib.Path, help='Read NUL-delimited Git paths from this file')
    parser.add_argument('--unknown-diff', action='store_true')
    parser.add_argument('--platforms', default='[]', help='JSON array of renderer runner images, empty for all')
    args = parser.parse_args()
    platforms = json.loads(args.platforms)
    if not isinstance(platforms, list) or not set(platforms) <= {os for os, _ in PLATFORMS}:
        parser.error('renderer platforms must be a JSON array of known runner images')
    if args.event == 'workflow_call' and not args.trusted_ref:
        parser.error('reusable validation requires both requested and trusted commit SHAs')
    refs = list(dict.fromkeys(ref for ref in (args.requested, args.trusted_ref) if ref))
    if not args.requested or any(not re.fullmatch('[0-9a-f]{40}', ref) for ref in refs):
        parser.error('validation requires immutable full commit SHAs')
    changed = args.changed
    if args.changed_file:
        changed.extend(os.fsdecode(path) for path in args.changed_file.read_bytes().split(b'\0') if path)
    selected = (args.event in ('workflow_call', 'workflow_dispatch') or args.unknown_diff
                or affected(args.suite, changed))
    if args.suite == 'renderer':
        rows = [dict(ref=ref, os=os, backend=backend,
                     controls_required=args.event != 'workflow_call' or ref == args.trusted_ref)
                for ref in refs for os, backend in PLATFORMS if not platforms or os in platforms]
    else:
        rows = [dict(ref=ref, os='ubuntu-26.04') for ref in refs]
    print(json.dumps({'include': rows if selected else []}))


if __name__ == '__main__':
    main()
