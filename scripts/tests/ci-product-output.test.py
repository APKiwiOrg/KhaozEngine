#!/usr/bin/env python3
"""The compiled output that product jobs share: its archives, the steps that make and use it, and the one count of the parts."""
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest

from packed_gpu_gate_workflows import Document, execute

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'scripts/ci-product-output.py'
SCOPED_RUN = runpy.run_path(str(Path(__file__).with_name('ci-product-build.test.py')))['ScopedRun']
WORKFLOW = Document('product-ci.yml', (ROOT / '.github/workflows/product-ci.yml').read_text()).read()['jobs']
ACTION = Document('action.yml', (ROOT / '.github/actions/product-build/action.yml').read_text()).read()
A, B, C, D = (f'{name}.Tests/{name}.Tests.csproj' for name in ('Alpha', 'Beta', 'Gamma', 'Delta'))
PARTS = [[A, B], [C]]
ENGINE = 'Engine/Engine.csproj'
SMOKE = 'Smoke/SmokeCompile.csproj'
ASSEMBLIES = [*(f'Engine/bin/Release/{framework}/Engine.dll' for framework in ('net10.0', 'netstandard2.0')),
              'Smoke/bin/Release/net10.0/Alpha.Tests.dll']


def library(project):
    return Path(project).parent / 'bin/Release/net10.0' / f'{Path(project).stem}.dll'


class ArchiveTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='product-output-')
        self.addCleanup(temporary.cleanup)
        self.scratch = Path(temporary.name).resolve()
        self.checkout, self.archives = self.scratch / 'checkout', self.scratch / 'archives'
        self.checkout.mkdir()
        self.git('init', '-q')
        for project in (A, B, C, D, ENGINE, SMOKE, 'NotBuilt/NotBuilt.csproj'):
            path = self.checkout / project
            path.parent.mkdir()
            path.touch()
        self.git('add', '.')
        self.git('commit', '-q', '-m', 'the tested commit')
        for project in (A, B, C, D):
            self.compile(library(project), f'compiled {project}')
        for path in (*ASSEMBLIES, 'Engine/bin/Release/net10.0/Dependency.dll', 'Engine/obj/Release/net10.0/ref/Reference.dll',
                     *(path.replace('/bin/', '/obj/') for path in ASSEMBLIES)):
            self.compile(path, 'compiled Engine')

    def compile(self, path, text):
        (self.checkout / path).parent.mkdir(parents=True, exist_ok=True)
        (self.checkout / path).write_text(text)

    def git(self, *arguments):
        subprocess.run(['git', '-c', 'user.name=test', '-c', 'user.email=test@example.invalid', '-c', 'core.hooksPath=/dev/null',
                        '-c', 'commit.gpgSign=false', *arguments], cwd=self.checkout, check=True)

    def output(self, command, roots, *, parts=PARTS, run='7', checkout=None):
        path = self.scratch / 'selection.json'
        path.write_text(json.dumps({'test_part_roots': parts, 'output_roots': roots}))
        return subprocess.run([sys.executable, '-B', str(SCRIPT), command, str(path), str(self.archives)],
                              cwd=checkout or self.checkout, env={**os.environ, 'GITHUB_RUN_ID': run, 'COPYFILE_DISABLE': '1'},
                              capture_output=True, text=True)

    def pack(self):
        packed = self.output('pack', [A, C, D])
        self.assertEqual(0, packed.returncode, packed.stderr)
        self.clear()

    def clear(self):
        for project in (A, B, C, D, ENGINE, SMOKE):
            shutil.rmtree(self.checkout / Path(project).parent / 'bin', ignore_errors=True)

    def unpacked(self, checkout=None):
        return {project for project in (A, B, C, D) if ((checkout or self.checkout) / library(project)).is_file()}

    def unpacked_assemblies(self):
        return sorted(str(path.relative_to(self.checkout)) for folder in ('Engine', 'Smoke') for path in (self.checkout / folder / 'bin').rglob('*.dll'))

    def refused(self, named, *arguments, **options):
        result = self.output('take', *arguments, **options)
        self.assertEqual(1, result.returncode, result.stderr)
        self.assertIn(named, result.stderr)
        self.assertEqual(set(), self.unpacked())

    def test_a_job_gets_the_archives_that_hold_what_it_reads(self):
        self.pack()
        for case, roots, expected in (('a part', PARTS[0], {A, B}), ('another part', PARTS[1], {C}),
                                      ('the product job', [A, C, D], {A, B, C, D}), ('some of its steps', [C, D], {C, D})):
            with self.subTest(case):
                taken = self.output('take', roots)
                self.assertEqual(0, taken.returncode, taken.stderr)
                self.assertEqual(expected, self.unpacked())
                self.assertEqual(f'compiled {roots[0]}', (self.checkout / library(roots[0])).read_text())
                self.assertEqual(ASSEMBLIES, self.unpacked_assemblies(), 'the package boundary checks read every compiled package')
                self.clear()

    def test_a_job_refuses_archives_that_differ_from_its_plan_and_unpacks_nothing(self):
        self.pack()
        elsewhere = self.scratch / 'elsewhere'
        shutil.copytree(self.checkout, elsewhere)
        for job, roots in (('part', [C]), ('product', [A, C, D])):
            for case, key, options in (
                ('another run', 'run', {'run': '8'}),
                ('another number of parts', 'parts', {'parts': [*PARTS, ['Later.Tests/Later.Tests.csproj']]}),
                ('other projects', 'projects', {'parts': [[A], [B, C]]}),
                ('another workspace', 'workspace', {'checkout': elsewhere}),
            ):
                with self.subTest(case, job=job):
                    self.refused(key, roots, **options)
        self.assertEqual(set(), self.unpacked(elsewhere))
        with self.subTest('another commit'):
            self.git('commit', '-q', '--allow-empty', '-m', 'a later commit')
            self.refused('commit', PARTS[0])

    def test_a_job_refuses_an_archive_that_is_missing_or_is_another_one(self):
        self.pack()
        for suffix in ('json', 'tar.zst'):
            for name in ('product', 'part-2', 'packages'):
                moved = self.archives / f'{name}.{suffix}'
                moved.rename(self.scratch / 'aside')
                with self.subTest(f'no {name}.{suffix}'):
                    self.assertEqual(1, self.output('take', [A, C, D]).returncode)
                    if suffix == 'json':
                        self.assertEqual(set(), self.unpacked())
                    self.clear()
                (self.scratch / 'aside').rename(moved)
        for suffix in ('json', 'tar.zst'):
            (self.archives / f'part-1.{suffix}').replace(self.archives / f'part-2.{suffix}')
        self.refused('archive', [C])

    def test_a_test_project_without_compiled_output_fails_the_pack_and_the_job(self):
        for project, archive in ((B, 'part-1'), (D, 'product')):
            with self.subTest(archive):
                (self.checkout / library(project)).unlink(missing_ok=True)
                packed = self.output('pack', [A, C, D])
                self.assertEqual(1, packed.returncode)
                self.assertIn(project, packed.stderr)
                shutil.rmtree(self.archives)
                (self.checkout / library(project)).write_text('')
        self.pack()
        for archive, roots, missing in (('part-1', PARTS[0], B), ('product', [A, C, D], D), ('packages', PARTS[0], ASSEMBLIES[1])):
            whole = (self.archives / f'{archive}.tar.zst').read_bytes()
            subprocess.run(['sh', '-c', 'tar -cf - -T /dev/null | zstd -q -f -o "$0"', str(self.archives / f'{archive}.tar.zst')], check=True)
            taken = self.output('take', roots)
            self.assertEqual(1, taken.returncode)
            self.assertIn(missing, taken.stderr)
            (self.archives / f'{archive}.tar.zst').write_bytes(whole)
            self.clear()

    def test_a_compiled_package_without_its_own_assembly_fails_the_pack(self):
        for case, project, missing in (('one framework', ENGINE, ASSEMBLIES[1]), ('a name from an import', SMOKE, ASSEMBLIES[2]),
                                       ('nothing the compiler wrote', SMOKE, ASSEMBLIES[2].replace('/bin/', '/obj/'))):
            with self.subTest(case):
                (self.checkout / missing).unlink()
                packed = self.output('pack', [A, C, D])
                self.assertEqual(1, packed.returncode)
                self.assertIn(project, packed.stderr)
                shutil.rmtree(self.archives)
                self.compile(missing, 'compiled again')


class StepTests(unittest.TestCase):
    def steps(self, output, *, shader_build='false', takes=None):
        run = SCOPED_RUN({'inputs.output': output, 'steps.plan.outputs.takes': takes or str(output == 'take').lower(),
                          'steps.plan.outputs.native-test-stage': 'true', 'steps.plan.outputs.shader-build': shader_build})
        return run, [step for step in ACTION['runs']['steps'] if run.holds(run.condition(step.get('if', True)))]

    def holding(self, steps, key, text):
        return [index for index, step in enumerate(steps) if text in step.get(key, '')]

    def test_a_job_that_tests_names_its_processor_once(self):
        for output, prints in (('', 1), ('take', 1), ('pack', 0)):
            with self.subTest(output=output):
                _, steps = self.steps(output)
                self.assertEqual(prints, len(self.holding(steps, 'run', 'print-processor-facts.sh')))
        for job in ('linux', 'product-tests'):
            self.assertFalse(self.holding(WORKFLOW[job]['steps'], 'run', 'print-processor-facts.sh'), job)

    def test_a_job_that_takes_an_output_stages_it_and_compiles_nothing(self):
        for shader_build in ('true', 'false'):
            with self.subTest(shader_build=shader_build):
                _, steps = self.steps('take', shader_build=shader_build)
                self.assertFalse(self.holding(steps, 'run', 'dotnet build') + self.holding(steps, 'uses', 'upload-artifact'))
                order = [self.holding(steps, key, text) for key, text in (
                    ('uses', 'physics-test-stage'), ('uses', 'download-artifact'), ('run', 'ci-product-output.py take'),
                    ('run', 'dotnet restore obj/ci-product/output.slnx'), ('run', 'obj/ci-product/output.slnx -t:StageNativeTestOutput'))]
                self.assertEqual([1] * len(order), [len(found) for found in order])
                self.assertEqual(sorted(order), order)
                for key, text in (('run', 'spirv-tools'), ('uses', 'slangc-cache')):
                    self.assertEqual(shader_build == 'true', bool(self.holding(steps, key, text)))
        self.assertEqual('1', WORKFLOW['product-tests']['env']['KHAOZ_REQUIRE_SPIRV_VAL'])

    def test_a_job_whose_steps_read_no_output_takes_and_compiles_nothing(self):
        _, steps = self.steps('take', takes='false')
        self.assertFalse(self.holding(steps, 'uses', '-artifact') + self.holding(steps, 'run', 'dotnet '))

    def test_the_packing_job_compiles_every_root_without_the_library_and_keeps_its_archives_for_a_day(self):
        run, steps = self.steps('pack')
        compile_step, = self.holding(steps, 'run', 'dotnet build obj/ci-product/product.slnx')
        self.assertEqual('true', run.text(steps[compile_step]['env']['KhaozNativeStageLater']))
        for check in ('check-shader-package-graph.py', 'Unexpected Debug outputs'):
            self.assertIn(check, steps[compile_step]['run'])
        self.assertTrue(self.holding(steps, 'run', 'spirv-tools'))
        self.assertFalse(self.holding(steps, 'uses', 'physics-test-stage'))
        upload, = self.holding(steps, 'uses', 'upload-artifact')
        self.assertEqual((1, '${{ github.run_attempt > 1 }}'),
                         (steps[upload]['with']['retention-days'], steps[upload]['with']['overwrite']))
        # Linux x64 product compiled these roots itself before, and still does without a ready output.
        product, output = (step['with'] for name in ('linux', 'product-test-output') for step in WORKFLOW[name]['steps']
                           if step.get('name') == 'Build')
        for given in ('full', 'segments', 'test-part'):
            self.assertEqual(product.get(given), output.get(given), given)

    def test_a_job_that_compiles_for_itself_stages_the_library_first_and_shares_nothing(self):
        run, steps = self.steps('')
        stage, = self.holding(steps, 'uses', 'physics-test-stage')
        compile_step, = self.holding(steps, 'run', 'dotnet build obj/ci-product/product.slnx')
        self.assertLess(stage, compile_step)
        self.assertEqual('false', run.text(steps[compile_step]['env']['KhaozNativeStageLater']))
        self.assertFalse(self.holding(steps, 'uses', '-artifact') + self.holding(steps, 'run', 'ci-product-output.py'))

    def test_the_jobs_ask_for_the_output_that_scope_decided(self):
        for job in ('linux', 'product-tests'):
            build, = [step for step in WORKFLOW[job]['steps'] if step.get('name') == 'Build']
            for ready, output in (('true', 'take'), ('false', '')):
                run = SCOPED_RUN({'needs.scope.outputs.ready-build': ready})
                self.assertEqual(output, run.text(build['with']['output']), job)
        build, = [step for step in WORKFLOW['product-test-output']['steps'] if step.get('name') == 'Build']
        self.assertEqual('pack', build['with']['output'])

    def test_the_product_job_learns_the_same_suites_on_both_ways(self):
        """Its later steps ask these outputs of the action which suites to run."""
        suites = ('sql-catalog', 'sql-accounts', 'sql-server', 'Foundation', 'FloatingPoint')
        build, = [step['with'] for step in WORKFLOW['linux']['steps'] if step.get('name') == 'Build']
        for full, segments, expected in (('true', [], set(suites)), ('false', ['foundation', 'map-doc', 'sql-accounts'], {'Foundation', 'sql-accounts'})):
            answers = []
            for ready in ('true', 'false'):
                scope = SCOPED_RUN({'needs.scope.outputs.ready-build': ready, 'needs.scope.outputs.full': full,
                                    'needs.scope.outputs.segments': json.dumps(segments), 'needs.scope.outputs.native': 'true'})
                run = SCOPED_RUN({f'inputs.{name}': scope.text(value) for name, value in build.items()} | {'inputs.test-part': ''})
                plan, = [step for step in ACTION['runs']['steps'] if step.get('id') == 'plan' and run.holds(run.condition(step.get('if', True)))]
                planned = execute(ROOT, plan['shell'], plan['run'], tuple((key, run.text(value)) for key, value in plan['env'].items()))
                answered = SCOPED_RUN({f'steps.plan.outputs.{name}': value for name, value in planned.items()})
                answers.append({name: answered.text(ACTION['outputs'][name]['value']) for name in suites})
            self.assertEqual(answers[0], answers[1])
            self.assertEqual(expected, {name for name, value in answers[0].items() if value == 'true'})


class PartCountTests(unittest.TestCase):
    """Other weights change the number of parts, and everything that counts parts has to follow."""

    @classmethod
    def setUpClass(cls):
        temporary = tempfile.TemporaryDirectory(prefix='product-parts-')
        cls.addClassCleanup(temporary.cleanup)
        cls.copy = Path(temporary.name).resolve()
        for path in subprocess.check_output(['git', 'ls-files', '-z', 'scripts', 'native/scripts', '.github'], cwd=ROOT,
                                            text=True).split('\0')[:-1]:
            if (ROOT / path).is_file():
                (cls.copy / path).parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(ROOT / path, cls.copy / path)
        projects = cls.copy / '.github/ci-projects.json'
        manifest = json.loads(projects.read_text())
        for entry in manifest.values():
            entry.pop('seconds', None)
        projects.write_text(json.dumps(manifest))

    def ask(self, code):
        result = subprocess.run([sys.executable, '-B', '-c', code], cwd=self.copy, capture_output=True, text=True,
                                env={**os.environ, 'PYTHONPATH': str(self.copy / 'scripts')})
        self.assertEqual(0, result.returncode, result.stderr)
        return json.loads(result.stdout)

    def test_every_reader_of_the_count_takes_it_from_the_weights(self):
        planned = self.ask('import json, runpy; print(json.dumps(runpy.run_path("scripts/ci-product-build.py")["full_test_parts"]()))')
        self.assertEqual([1, 2], planned)
        rows = self.ask('import json, packed_gpu_gate_routes as routes\n'
                        'print(json.dumps([row.job for row in routes.product() if row.name.startswith("tests/")]))')
        self.assertEqual([f'Test: product ({part})' for part in planned], rows)
        missing = self.ask('''
import json, qualification_product_run as qualification
run = dict(databaseId=1, headBranch="main", headSha="a" * 40)
found = dict(id=1, run_attempt=1, head_branch="main", head_sha="a" * 40)
resolver = dict(github_object=lambda path: found, matches_run=lambda *_: True, jobs_in_attempt=lambda *_: [], successful_job=bool,
                RID_ARTIFACTS=(), LIBRARIES=(), WORLD_DATA_JOBS=(), PACKAGE_JOB="Package: native")
try:
    qualification.pinned_jobs(resolver, run, 1)
except qualification.FeedRefusal as refusal:
    print(json.dumps([name for name in refusal.identifiers["missing"] if name.startswith("Test: product (")]))
''')
        self.assertEqual([f'Test: product ({part})' for part in planned], missing)

    def test_a_merge_group_vouches_for_exactly_the_parts_the_weights_give(self):
        event = self.copy / 'event.json'
        event.write_text('{}')
        windows = self.ask('import json, runpy; print(json.dumps(runpy.run_path("scripts/ci-product-build.py")["full_windows_test_parts"]()))')
        for parts, accepted in (([1, 2], True), ([1], False), ([1, 2, 3], False)):
            with self.subTest(parts=parts):
                result = subprocess.run(
                    [sys.executable, '-B', 'scripts/ci-prior-pr-verdict.py', '--merge-group', str(event), '--scope-full', 'true',
                     '--scope-reason', 'Full run: build/x.targets changes shared files', '--product-test-parts', json.dumps(parts),
                     '--windows-test-parts', json.dumps(windows), '9'],
                    cwd=self.copy, env={**os.environ, 'GITHUB_REPOSITORY': 'example/engine'}, capture_output=True, text=True)
                # The empty event stops an accepted list at the lookup, which ends with 3.
                self.assertEqual(3 if accepted else 2, result.returncode, result.stderr)

    def test_the_matrix_and_the_total_follow_the_plan(self):
        job = WORKFLOW['product-tests']
        parts = list(range(1, 9))
        self.assertEqual(parts, SCOPED_RUN({'needs.scope.outputs.test-parts': json.dumps(parts)}).value(job['strategy']['matrix'])['part'])
        build, = [step for step in job['steps'] if step.get('name') == 'Build']
        self.assertEqual('8/8', SCOPED_RUN({'matrix.part': 8, 'strategy.job-total': 8}).text(build['with']['test-part']))


if __name__ == '__main__':
    unittest.main()
