#!/usr/bin/env python3
"""Run the selector against controlled diffs and immutable call inputs."""
import fnmatch
import json
import os
import pathlib
import re
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest

from side_by_side import SideBySide

ROOT = pathlib.Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'scripts/renderer-tooling-selection.py'
A, B = 'a' * 40, 'b' * 40


class SelectionTests(unittest.TestCase):
    def select(self, *args, success=True):
        result = subprocess.run([sys.executable, str(SCRIPT), *args], capture_output=True, text=True, check=False)
        self.assertEqual(result.returncode == 0, success, result.stderr)
        return json.loads(result.stdout) if success else None

    def test_push_selects_only_renderer_inputs(self):
        for path in ['tools/Renderer.Perf.Tooling.Tests/Gpu/RendererPerf/RendererPerfUnit.cs',
                     'KhaozEngine.Render.Tests/Gpu/BackendProviderScope.cs',
                     'test-shared/AllocationMeasurement.cs', '.testhealth-baseline']:
            self.assertEqual(len(self.select('--event', 'push', '--ref', A, '--changed', path)['include']), 3)
        for path in ['KhaozEngine.Audio/AudioBus.cs', 'scripts/check-dashes.sh']:
            self.assertEqual(self.select('--event', 'pull_request', '--ref', A,
                                         '--changed', path), {'include': []})

    def test_call_validates_both_immutable_refs_and_deduplicates_equal_refs(self):
        rows = self.select('--event', 'workflow_call', '--suite', 'renderer', '--ref', B, '--trusted-ref', A)['include']
        self.assertEqual(len(rows), 6)
        self.assertEqual({row['ref'] for row in rows}, {A, B})
        self.assertEqual({row['os'] for row in rows}, {'ubuntu-26.04', 'windows-latest', 'macos-26'})
        self.assertEqual({(row['ref'], row.get('controls_required', True)) for row in rows},
                         {(A, True), (B, False)})
        same = self.select('--event', 'workflow_call', '--suite', 'renderer', '--ref', A, '--trusted-ref', A)['include']
        self.assertEqual(len(same), 3)
        self.assertTrue(all(row['controls_required'] for row in same))
        for event in ('workflow_dispatch', 'push', 'pull_request'):
            direct = self.select('--event', event, '--ref', A, '--unknown-diff')['include']
            self.assertEqual(len(direct), 3)
            self.assertTrue(all(row['controls_required'] for row in direct))
        macos = self.select('--event', 'workflow_call', '--suite', 'renderer', '--ref', A, '--trusted-ref', A,
                            '--platforms', '["macos-26"]')['include']
        self.assertEqual([(row['os'], row['backend']) for row in macos], [('macos-26', 'metal-native')])
        self.select('--event', 'workflow_call', '--suite', 'renderer', '--ref', A, '--trusted-ref', A,
                    '--platforms', '["macos-15"]', success=False)

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/1910
    def test_a_renderer_step_is_skipped_only_where_it_has_no_job(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        allowed = {'headless': '${{ !contains(fromJSON(\'["pull_request","merge_group"]\'), github.event_name) '
                               "|| matrix.os != 'macos-26' }}",
                   'fft': "runner.os != 'Windows'", 'controls': "runner.os != 'Windows'"}
        for step, condition in allowed.items():
            with self.subTest(step=step):
                block = workflow.split(f"      - name: 'Test: renderer-{step}'\n", 1)[1].split('\n      - ', 1)[0]
                conditions = re.findall(r'^        if: (.+)$', block, re.M)
                self.assertEqual([condition], conditions)

    def test_renderer_control_gate_respects_checked_out_authorization_capability(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        block = workflow.split("      - name: 'Test: renderer-controls'\n", 1)[1].split('\n      - ', 1)[0]
        body = block.split('        run: |\n', 1)[1]
        commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
        fake_dotnet = """
function dotnet {
    Write-Output 'control theories invoked'
    New-Item -ItemType Directory -Path TestResults -Force | Out-Null
    Set-Content TestResults/control-output.trx $env:CONTROL_TRX
    $global:LASTEXITCODE = 0
}
"""
        with tempfile.TemporaryDirectory() as directory:
            def git(*args):
                return subprocess.check_output(['git', *args], cwd=directory, text=True).strip()

            git('init', '--quiet')
            git('-c', 'user.name=Fixture', '-c', 'user.email=fixture@example.invalid',
                'commit', '--quiet', '--no-gpg-sign', '--allow-empty', '-m', 'Legacy renderer tests')
            legacy = git('rev-parse', 'HEAD')
            tests_file = pathlib.Path(directory) / 'tools/Renderer.Perf.Tooling.Tests/Subfolder/Controls.cs'
            tests_file.parent.mkdir(parents=True)
            tests_file.write_text(
                'public void Compiled_compute_control_retains_its_native_output() {}\n'
                'public void Compiled_graphics_control_retains_its_native_output() {}\n')
            git('add', '--', str(tests_file))
            git('-c', 'user.name=Fixture', '-c', 'user.email=fixture@example.invalid',
                'commit', '--quiet', '--no-gpg-sign', '-m', 'Control theories')
            capable = git('rev-parse', 'HEAD')
            tests_file.write_text('public void Compiled_compute_control_retains_its_native_output() {}\n')
            git('add', '--', str(tests_file))
            git('-c', 'user.name=Fixture', '-c', 'user.email=fixture@example.invalid',
                'commit', '--quiet', '--no-gpg-sign', '-m', 'Incomplete control theories')
            partial = git('rev-parse', 'HEAD')

            for name, event, requested, trusted, checkout, total, passed, skipped, invoked, success in [
                    ('legacy authorization', 'workflow_call', legacy, capable, legacy, 0, 0, 0, False, True),
                    ('capable authorization', 'workflow_call', capable, legacy, capable, 9, 9, 0, True, True),
                    ('capable authorization with a skip', 'workflow_call', capable, legacy, capable, 9, 8, 1, True, False),
                    ('incomplete authorization', 'workflow_call', partial, capable, partial, 7, 7, 0, True, False),
                    ('trusted ref missing controls', 'workflow_call', capable, legacy, legacy, 0, 0, 0, True, False),
                    ('direct ref missing controls', 'workflow_dispatch', legacy, '', legacy, 0, 0, 0, True, False),
                    ('same requested and trusted ref', 'workflow_call', legacy, legacy, legacy, 0, 0, 0, True, False)]:
                with self.subTest(row=name):
                    rows = self.select('--event', event, '--ref', requested, '--trusted-ref', trusted)['include']
                    row = next(row for row in rows if row['ref'] == checkout)
                    git('checkout', '--quiet', checkout)
                    trx = (f'<TestRun><ResultSummary><Counters total="{total}" passed="{passed}" '
                           f'notExecuted="{skipped}" failed="0" /></ResultSummary></TestRun>')
                    result = subprocess.run(['pwsh', '-NoProfile', '-NonInteractive', '-Command', fake_dotnet + commands],
                                            cwd=directory, capture_output=True, text=True, check=False,
                                            env=dict(os.environ, CONTROL_TRX=trx,
                                                     CONTROLS_REQUIRED=str(row.get('controls_required', True)).lower()))
                    self.assertEqual('control theories invoked' in result.stdout, invoked, result.stderr)
                    self.assertEqual(result.returncode == 0, success, result.stderr)
        self.assertIn('CONTROLS_REQUIRED: ${{ matrix.controls_required }}', block)

    def test_explicit_inputs_refuse_mutable_refs_and_unknown_suites(self):
        for ref in ['main', '', 'a' * 39]:
            self.select('--event', 'workflow_call', '--suite', 'renderer', '--ref', ref, success=False)
        self.select('--event', 'workflow_call', '--suite', 'renderer', '--ref', A, '--trusted-ref', 'main', success=False)
        self.select('--event', 'workflow_call', '--suite', 'renderer', '--ref', A, success=False)
        self.select('--event', 'workflow_dispatch', '--suite', 'engine', '--ref', A, success=False)

    def test_reusable_completion_requires_every_selected_suite(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        marker = '      - name: Require completed tooling validation\n'
        self.assertIn(marker, workflow)
        block = workflow.split(marker, 1)[1]
        body = block.split('        run: |\n', 1)[1]
        commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
        for suite in ('renderer', 'items', 'nav', 'coverage', 'physics-trace'):
            for outcome in ('failure', 'cancelled', 'skipped', 'success'):
                with self.subTest(suite=suite, outcome=outcome):
                    result = subprocess.run(['bash', '-e', '-c', commands], capture_output=True, text=True,
                                            env=dict(os.environ, REQUIRED=str(suite == 'renderer').lower(),
                                                     SELECT_RESULT='success', RENDERER_RESULT=outcome,
                                                     SELECTED=json.dumps({suite: 'true'}),
                                                     RESULTS=json.dumps({suite: {'result': outcome}})), check=False)
                    self.assertEqual(result.returncode, 0 if outcome == 'success' else 1, result.stderr)

    def test_non_ascii_nav_path_reaches_selection_and_verdict(self):
        product = (ROOT / '.github/workflows/product-ci.yml').read_text()
        self.assertIn("product-pr-suites: ${{ needs.scope.outputs.pr-tooling-suites }}", product)
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        select = workflow.split('      - id: select\n', 1)[1].split('\n  renderer:', 1)[0]
        gate = workflow.split('      - name: Require completed tooling validation\n', 1)[1]

        def commands(step):
            return '\n'.join(line[10:] for line in step.split('        run: |\n', 1)[1].splitlines()
                             if line.startswith('          '))

        with tempfile.TemporaryDirectory() as directory:
            repo = pathlib.Path(directory)
            def git(*args):
                return subprocess.check_output(['git', '-c', 'user.name=Fixture', '-c', 'user.email=ci@example.test',
                                                '-c', 'core.hooksPath=/dev/null', '-c', 'commit.gpgSign=false', *args],
                                               cwd=repo, text=True).strip()

            git('init', '-q')
            git('commit', '--allow-empty', '-qm', 'Base')
            base = git('rev-parse', 'HEAD')
            changed = repo / 'tools/NavCapture.Research.Tests/Résumé.cs'
            changed.parent.mkdir(parents=True)
            changed.touch()
            git('add', 'tools')
            git('commit', '-qm', 'Change navigation research')
            head = git('rev-parse', 'HEAD')
            diff = runpy.run_path(str(ROOT / 'scripts/ci-product-build.py'))['changed_paths']
            diff.__globals__['ROOT'] = repo
            paths = diff(base)
            self.assertEqual(paths, [changed.relative_to(repo).as_posix()])
            planner = runpy.run_path(str(ROOT / 'scripts/ci_product_pr_routes.py'))
            event = repo / 'event.json'
            event.write_text('{"action":"synchronize","pull_request":{"labels":[]}}')
            plan = planner['plan_routes'](False, [], event, paths)
            self.assertTrue(plan[0]['nav'])
            suites = plan[5]
            self.assertEqual(suites, ['nav'])
            script = repo / 'scripts' / SCRIPT.name
            script.parent.mkdir()
            shutil.copyfile(SCRIPT, script)
            props = 'test-shared/RendererPerfShared.props'
            (repo / props).parent.mkdir()
            shutil.copyfile(ROOT / props, repo / props)
            output = repo / 'output'
            env = dict(os.environ, SUITE='renderer', CALLER_EVENT='pull_request', BASE_SHA=base,
                       PR_STAGE_SOURCE='retained', RENDERER_PLATFORMS='[]', REQUESTED_SHA=head,
                       CALL_SHA=head, TRUSTED_SHA=head, RUNNER_TEMP=directory, GITHUB_OUTPUT=str(output),
                       PRODUCT_PR_SUITES=json.dumps(suites), REQUIRED='false', SELECT_RESULT='success',
                       RENDERER_RESULT='skipped', SELECTED='{}', RESULTS='{"nav":{"result":"skipped"}}')
            for source in ('product', 'standalone'):
                with self.subTest(source=source):
                    output.write_text('')
                    selected = subprocess.run(['bash', '-e', '-c', commands(select)], cwd=repo, capture_output=True,
                                              text=True, env=dict(env, PRODUCT_PR='true' if source == 'product' else '',
                                                                  SELECTION_EVENT='pull_request' if source == 'product' else 'push'))
                    self.assertEqual(selected.returncode, 0, selected.stderr)
                    fields = dict(line.split('=', 1) for line in output.read_text().splitlines())
                    roster = {'renderer', 'items', 'nav', 'coverage', 'physics-trace'}
                    self.assertEqual({suite for suite in roster if fields[suite] == 'true'}, {'nav'})
            for outcome in ('skipped', 'failure', 'cancelled', 'success'):
                with self.subTest(outcome=outcome):
                    completion = subprocess.run(['bash', '-e', '-c', commands(gate)], cwd=repo, capture_output=True,
                                                text=True, env=dict(env, PRODUCT_PR='true',
                                                                    RESULTS=json.dumps({'nav': {'result': outcome}})))
                    self.assertEqual(completion.returncode, 0 if outcome == 'success' else 1, completion.stderr)

    def test_every_tooling_evidence_upload_allows_selective_retry(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        uploads = re.findall(r'uses: actions/upload-artifact@[^\n]+\n(.*?)(?=\n  \w|\Z)', workflow, re.S)
        self.assertEqual(len(uploads), 5)
        for upload in uploads:
            with self.subTest(upload=next(line.strip() for line in upload.splitlines() if 'name:' in line)):
                self.assertIn('overwrite: ${{ github.run_attempt > 1 }}', upload)
                self.assertIn('if-no-files-found: error', upload)

    def test_physics_trace_gate_requires_positive_executed_tests(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        job = workflow.split('\n  physics-trace:\n', 1)[1].split('\n  renderer-result:', 1)[0]
        marker = '      - name: Require executed physics trace tests\n'
        self.assertIn(marker, job)
        body = job.split(marker, 1)[1].split('        run: |\n', 1)[1].split('\n      - ', 1)[0]
        commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
        self.assertIn("--logger 'trx;LogFileName=physics-trace.trx' --results-directory TestResults", job)
        self.assertIn('path: TestResults/physics-trace.trx', job)
        with tempfile.TemporaryDirectory() as directory:
            results = pathlib.Path(directory) / 'TestResults'
            results.mkdir()
            report = results / 'physics-trace.trx'
            for counters, expected in (
                    ('<Counters total="2" executed="2" passed="2" />', True),
                    ('<Counters total="0" executed="0" />', False),
                    ('<Counters total="2" executed="0" notExecuted="2" />', False),
                    ('<Counters total="2" />', False),
                    ('', False)):
                with self.subTest(counters=counters):
                    report.write_text(f'<TestRun><ResultSummary>{counters}</ResultSummary></TestRun>')
                    result = subprocess.run(['pwsh', '-NoProfile', '-NonInteractive', '-Command', commands],
                                            cwd=directory, capture_output=True, text=True, check=False)
                    self.assertEqual(result.returncode == 0, expected, result.stderr)

    def test_tooling_trace_archive_stays_out_of_the_native_receipt_download(self):
        product = (ROOT / '.github/workflows/product-ci.yml').read_text()
        download = product.split('\n      - name: Compare packaged physics traces across RIDs\n', 1)[0]
        pattern = download.rsplit('          pattern: ', 1)[1].split('\n', 1)[0]
        native = re.search(r'name: (physics-trace-)\$\{\{ matrix\.rid \}\}', product)
        tooling = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        job = tooling.split('\n  physics-trace:\n', 1)[1].split('\n  renderer-result:', 1)[0]
        archive = re.search(r'name: (\S+)\$\{\{ matrix\.ref \}\}', job)
        self.assertIsNotNone(native)
        self.assertIsNotNone(archive)
        self.assertTrue(fnmatch.fnmatchcase(native.group(1) + 'linux-x64', pattern))
        self.assertFalse(fnmatch.fnmatchcase(archive.group(1) + A, pattern))

    def test_unknown_diff_runs_renderer_conservatively(self):
        self.assertEqual(len(self.select('--event', 'push', '--ref', A, '--unknown-diff')['include']), 3)

    def test_items_inputs_select_only_the_hosted_items_suite(self):
        for path in ['tools/Items.Benchmark.Tests/ItemsBenchmarkAcceptanceTests.cs',
                     'KhaozEngine.Benchmarks/Items/ItemsBenchmarkRunner.cs',
                     'KhaozEngine.Benchmarks/KhaozEngine.Benchmarks.csproj',
                     'KhaozEngine.Benchmarks/Baselines/items-sqlite-v1-seed915.json',
                     'test-shared/ItemsBenchmarkFields.cs',
                     'test-shared/ItemsBenchmarkFixtureDirectory.cs',
                     'KhaozEngine.Server.Tests/AllocSensitiveCollection.cs']:
            self.assertEqual(self.select('--event', 'push', '--suite', 'items', '--ref', A,
                                         '--changed', path)['include'], [dict(ref=A, os='ubuntu-26.04')])
            self.assertEqual(self.select('--event', 'push', '--suite', 'renderer', '--ref', A,
                                         '--changed', path), {'include': []})
        self.assertEqual(self.select('--event', 'pull_request', '--suite', 'items', '--ref', A,
                                     '--changed', 'KhaozEngine.Audio/AudioBus.cs'), {'include': []})

    def test_nav_inputs_select_only_the_hosted_research_suite(self):
        # The snapshot restore reflects over PhysicsNavBake's private constructor and reads the capture
        # types, so a change to any PhysicsNav source must run the research facts.
        for path in ['tools/NavCapture.Research.Tests/Research/NavCaptureSnapshot.cs',
                     'KhaozEngine.Movement/AssemblyInfo.cs', 'KhaozEngine.Movement/PhysicsNavBake.cs',
                     'KhaozEngine.Movement/PhysicsNavBake.Profiles.cs', 'KhaozEngine.Movement/PhysicsNavColumns.cs']:
            self.assertEqual(self.select('--event', 'push', '--suite', 'nav', '--ref', A,
                                         '--changed', path)['include'], [dict(ref=A, os='ubuntu-26.04')])
            for other in ['renderer', 'items']:
                self.assertEqual(self.select('--event', 'push', '--suite', other, '--ref', A,
                                             '--changed', path), {'include': []})
        for path in ['KhaozEngine.Movement/GroundNavigation.cs', 'KhaozEngine.Audio/AudioBus.cs',
                     'tools/Items.Benchmark.Tests/ItemsBenchmarkAcceptanceTests.cs']:
            self.assertEqual(self.select('--event', 'pull_request', '--suite', 'nav', '--ref', A,
                                         '--changed', path), {'include': []})

    def test_world_data_stage_changes_select_items_and_nav(self):
        for path in ('build/WorldDataTestStage.targets', 'scripts/world_data_projects.py',
                     'scripts/resolve-release-test-stage.sh', 'scripts/resolve-native-stage.py',
                     'scripts/native_host_stage.py', 'scripts/native_compile_inputs.py',
                     'scripts/gpu_test_library.py', 'native/scripts/build-qualified.py',
                     'native/scripts/check-native-abi.py', 'native/scripts/check-native-abi-bump.py',
                     '.github/actions/physics-test-stage/action.yml',
                     'scripts/gpu_suite_stage.py', 'native/scripts/check-stage.py',
                     'native/scripts/compile_commands.py', 'native/scripts/native_archive.py',
                     'native/scripts/native_isa.py', 'native/scripts/native_notices.py',
                     'native/scripts/native_pdb_lines.py', 'native/scripts/native_pose_object.py',
                     'native/scripts/native_sub_builds.py', 'native/scripts/native_separate_tests.py',
                     'native/cmake/ClangClSubBuild.cmake',
                     'native/scripts/check-checkpoint-reads.py', 'native/scripts/checkpoint_commands.py',
                     'native/scripts/checkpoint_includes.py', 'native/scripts/write_checkpoint_identity.py',
                     'native/scripts/ninja_qualification.py'):
            for event in ('push', 'pull_request'):
                for suite in ('items', 'nav'):
                    with self.subTest(path=path, event=event, suite=suite):
                        self.assertEqual(self.select('--event', event, '--suite', suite, '--ref', A,
                                                     '--changed', path)['include'], [dict(ref=A, os='ubuntu-26.04')])

    def test_cpu_dispatch_and_shared_inputs_select_explicit_projects(self):
        for suite in ['items', 'nav', 'coverage']:
            self.assertEqual(self.select('--event', 'workflow_dispatch', '--suite', suite, '--ref', A)['include'],
                             [dict(ref=A, os='ubuntu-26.04')])
            for path in ['Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
                     '.testhealth-baseline', '.filesize-baseline', 'nuget.config', 'global.json',
                     '.gitattributes', '.config/dotnet-tools.json', 'scripts/build-release-tests.sh',
                     '.github/workflows/tooling-validation.yml']:
                self.assertEqual(len(self.select('--event', 'push', '--suite', suite, '--ref', A,
                                             '--changed', path)['include']), 1)
            self.assertEqual(len(self.select('--event', 'push', '--suite', suite, '--ref', A,
                                             '--unknown-diff')['include']), 1)

    def test_items_trx_gate_requires_the_named_pass_without_skips(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        marker = '      - name: Require named Items acceptance pass\n'
        self.assertIn(marker, workflow)
        block = workflow.split(marker, 1)[1]
        body = block.split('        run: |\n', 1)[1].split('\n      - ', 1)[0]
        commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
        name = ('KhaozEngine.Tests.Benchmarks.ItemsBenchmarkAcceptanceTests.'
                'A_quick_run_measures_every_budget_and_coalesces_the_crafts_into_ONE_commit')
        with tempfile.TemporaryDirectory() as directory:
            results = pathlib.Path(directory) / 'TestResults'
            results.mkdir()
            for total, passed, skipped, test_name, outcome, success in [
                    (1, 1, 0, name, 'Passed', True), (0, 0, 0, name, 'Passed', False),
                    (1, 0, 1, name, 'NotExecuted', False), (1, 1, 0, 'Wrong.fact', 'Passed', False),
                    (1, 0, 0, name, 'Failed', False)]:
                (results / 'items.trx').write_text(
                    f'<TestRun><ResultSummary><Counters total="{total}" passed="{passed}" '
                    f'notExecuted="{skipped}" failed="{int(outcome == "Failed")}" /></ResultSummary>'
                    f'<Results><UnitTestResult testName="{test_name}" outcome="{outcome}" /></Results></TestRun>')
                result = subprocess.run(['pwsh', '-NoProfile', '-NonInteractive', '-Command', commands],
                                        cwd=directory, capture_output=True, text=True, check=False)
                self.assertEqual(result.returncode == 0, success, result.stderr)

    def test_workflow_preserves_explicit_routes_and_selects_all_pr_suites_once(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        block = workflow.split('      - id: select\n', 1)[1].split('\n  renderer:', 1)[0]
        body = block.split('        run: |\n', 1)[1]
        commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
        with tempfile.TemporaryDirectory() as directory:
            output = pathlib.Path(directory) / 'output'
            roster = {'renderer', 'items', 'nav', 'coverage', 'physics-trace'}
            for event, suite, source, caller_suites, platforms in (
                ('workflow_dispatch', 'items', '', [], []),
                ('workflow_dispatch', 'nav', '', [], []),
                ('workflow_dispatch', 'coverage', '', [], []),
                ('workflow_call', 'coverage', '', [], []),
                ('workflow_dispatch', 'physics-trace', '', [], []),
                ('workflow_call', 'physics-trace', '', [], []),
                ('workflow_dispatch', 'renderer', '', [], []),
                ('workflow_call', 'renderer', '', [], []),
                ('pull_request', 'renderer', 'current', sorted(roster), []),
                ('pull_request', 'renderer', 'unavailable', ['items', 'coverage'], []),
                ('merge_group', 'renderer', 'current', ['renderer', 'nav'], []),
                ('push', 'renderer', 'retained', ['coverage', 'nav'], []),
                ('merge_group', 'renderer', 'retained', ['renderer', 'nav'], ['macos-26']),
            ):
                output.write_text('')
                product_pr = bool(caller_suites)
                result = subprocess.run(['bash', '-c', commands], cwd=ROOT, capture_output=True, text=True,
                                        env=dict(os.environ, SELECTION_EVENT='workflow_call' if product_pr else event,
                                                 SUITE=suite, CALLER_EVENT=event,
                                                 PRODUCT_PR=str(product_pr).lower(), PRODUCT_PR_SUITES=json.dumps(caller_suites),
                                                 PR_STAGE_SOURCE=source, BASE_SHA='', REQUESTED_SHA=A,
                                                 RENDERER_PLATFORMS=json.dumps(platforms),
                                                 CALL_SHA=A if product_pr else B,
                                                 TRUSTED_SHA=A if product_pr or event == 'workflow_call' else '',
                                                 GITHUB_OUTPUT=str(output)), check=False)
                self.assertEqual(result.returncode, 0, result.stderr)
                fields = dict(line.split('=', 1) for line in output.read_text().splitlines())
                selected = set(caller_suites) if product_pr else {suite}
                self.assertEqual({key for key in roster if fields[key] == 'true'}, selected)
                for other in roster - selected:
                    self.assertEqual(fields[other], 'false')
                    other_matrix = 'matrix' if other == 'renderer' else other + '-matrix'
                    self.assertEqual(json.loads(fields[other_matrix]), {'include': []})
                if 'renderer' in selected:
                    rows = json.loads(fields['matrix'])['include']
                    self.assertEqual({row['os'] for row in rows},
                                     set(platforms) or {'ubuntu-26.04', 'windows-latest', 'macos-26'})
                if 'nav' in selected:
                    self.assertEqual({row['os'] for row in json.loads(fields['nav-matrix'])['include']},
                                     {'ubuntu-26.04'})
            result = subprocess.run(['bash', '-c', commands], cwd=ROOT, capture_output=True, text=True,
                                    env=dict(os.environ, SELECTION_EVENT='workflow_call', SUITE='unknown',
                                             PRODUCT_PR='', PRODUCT_PR_SUITES='[]', PR_STAGE_SOURCE='',
                                             RENDERER_PLATFORMS='[]',
                                             REQUESTED_SHA=A, CALL_SHA=B, TRUSTED_SHA=A,
                                             GITHUB_OUTPUT=str(output)), check=False)
            self.assertNotEqual(result.returncode, 0)
            result = subprocess.run(['bash', '-c', commands], cwd=ROOT, capture_output=True, text=True,
                                    env=dict(os.environ, SELECTION_EVENT='workflow_dispatch', SUITE='renderer',
                                             PRODUCT_PR='', PRODUCT_PR_SUITES='[]', PR_STAGE_SOURCE='',
                                             RENDERER_PLATFORMS='"macos-26"', REQUESTED_SHA=A, CALL_SHA=B,
                                             TRUSTED_SHA='', GITHUB_OUTPUT=str(output)), check=False)
            self.assertNotEqual(result.returncode, 0)

    def test_nav_trx_gate_requires_every_named_pass_without_skips(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        marker = '      - name: Require named navigation research passes\n'
        self.assertIn(marker, workflow)
        body = workflow.split(marker, 1)[1].split('        run: |\n', 1)[1].split('\n      - ', 1)[0]
        commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
        names = ['KhaozEngine.Tests.Movement.Research.' + name for name in [
            'NavCaptureResearchTests.OneCapturePreservesFixtureColumnsAndSeparatesStages',
            'NavCaptureSnapshotTests.RestoredSnapshotRetainsEveryBitWithoutSamplingPhysics',
            'NavCaptureSnapshotTests.RestoredFixtureBuildsTheSameCanonicalBakeAsFreshCapture']]
        cases = [(names, ['Passed'] * 3, True), ([], [], False),
                 (names, ['Passed', 'NotExecuted', 'Passed'], False),
                 (names, ['Passed', 'Failed', 'Passed'], False),
                 ([*names[:2], 'Wrong.fact'], ['Passed'] * 3, False),
                 ([names[0]] * 3, ['Passed'] * 3, False)]
        with tempfile.TemporaryDirectory() as directory:
            results = pathlib.Path(directory) / 'TestResults'
            results.mkdir()
            for test_names, outcomes, success in cases:
                counters = (f'total="{len(outcomes)}" passed="{outcomes.count("Passed")}" '
                            f'notExecuted="{outcomes.count("NotExecuted")}" failed="{outcomes.count("Failed")}"')
                rows = ''.join(f'<UnitTestResult testName="{name}" outcome="{outcome}" />'
                               for name, outcome in zip(test_names, outcomes))
                (results / 'nav.trx').write_text(
                    f'<TestRun><ResultSummary><Counters {counters} /></ResultSummary><Results>{rows}</Results></TestRun>')
                result = subprocess.run(['pwsh', '-NoProfile', '-NonInteractive', '-Command', commands],
                                        cwd=directory, capture_output=True, text=True, check=False)
                self.assertEqual(result.returncode == 0, success, result.stderr)

    def test_coverage_selects_headless_tools_and_runtime_dependencies_only(self):
        for path in ['build/FloatUlp.cs', 'build/FloatUlp.targets',
                     '.github/workflows/gpu-vulkan-sync.yml',
                     'tools/Coverage.Verify/Program.cs', 'tools/Coverage.Verify.Tests/CoverageVerifyProcessTests.cs',
                     'KhaozEngine.Render3D/Coverage/Table/CoverageRecessionTableBinary.cs',
                     'KhaozEngine.Render3D/Coverage/Gpu/CoverageCarryBatch.cs',
                     'KhaozEngine.Render3D/Models/GltfLoader.Coverage.cs',
                     'KhaozEngine.Render3D/Scene3D.CoveragePrepare.cs',
                     'KhaozEngine.Attachments/EquipmentCoverageJson.cs',
                     'KhaozEngine.Attachments.Render3D/HostCoverageBinding.cs']:
            self.assertEqual(self.select('--event', 'push', '--suite', 'coverage', '--ref', A,
                                         '--changed', path)['include'], [dict(ref=A, os='ubuntu-26.04')])
            for other in ['renderer', 'items', 'nav']:
                self.assertEqual(self.select('--event', 'push', '--suite', other, '--ref', A,
                                             '--changed', path), {'include': []})
        self.assertEqual(self.select('--event', 'push', '--suite', 'coverage', '--ref', A,
                                     '--changed', 'KhaozEngine.Audio/AudioBus.cs'), {'include': []})
        self.assertEqual(self.select('--event', 'push', '--suite', 'coverage', '--ref', A,
                                     '--changed', '.github/workflows/gpu-hosted-bench.yml')['include'],
                         [dict(ref=A, os='ubuntu-26.04')])

    def test_coverage_trx_gate_requires_nonempty_process_evidence_without_skips(self):
        workflow = (ROOT / '.github/workflows/tooling-validation.yml').read_text()
        body = workflow.split('      - name: Require nonempty coverage passes without skips\n', 1)[1]
        body = body.split('        run: |\n', 1)[1].split('\n      - ', 1)[0]
        commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
        name = 'KhaozEngine.Tests.CoverageTooling.CoverageVerifyProcessTests.Process_fact'
        cases = [([name], ['Passed'], True), ([], [], False),
                 ([name], ['NotExecuted'], False), ([name], ['Failed'], False),
                 (['Wrong.fact'], ['Passed'], False)]
        with tempfile.TemporaryDirectory() as directory:
            results = pathlib.Path(directory) / 'TestResults'
            results.mkdir()
            for names, outcomes, success in cases:
                counts = (f'total="{len(outcomes)}" passed="{outcomes.count("Passed")}" '
                          f'notExecuted="{outcomes.count("NotExecuted")}" failed="{outcomes.count("Failed")}"')
                rows = ''.join(f'<UnitTestResult testName="{n}" outcome="{o}" />' for n, o in zip(names, outcomes))
                (results / 'coverage.trx').write_text(
                    f'<TestRun><ResultSummary><Counters {counts} /></ResultSummary><Results>{rows}</Results></TestRun>')
                result = subprocess.run(['pwsh', '-NoProfile', '-NonInteractive', '-Command', commands],
                                        cwd=directory, capture_output=True, text=True, check=False)
                self.assertEqual(result.returncode == 0, success, result.stderr)


def load_tests(loader, _tests, _pattern):
    return SideBySide(loader.loadTestsFromTestCase(SelectionTests))


if __name__ == '__main__':
    unittest.main()
