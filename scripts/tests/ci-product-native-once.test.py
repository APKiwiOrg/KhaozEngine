#!/usr/bin/env python3
"""Check that the product jobs leave out exactly the tests that the native jobs of the same run have."""
import itertools
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
PLANNER = runpy.run_path(str(ROOT / 'scripts/ci-product-build.py'))
NATIVE = runpy.run_path(str(ROOT / 'native/scripts/run-managed-tests.py'))
WORKFLOW = (ROOT / '.github/workflows/product-ci.yml').read_text()
CATEGORIES = ('Native', 'NativePhysics', 'LiveSocket', 'Diagnostic')
FIXTURES = ('VulkanFixture', 'GpuCandidate', 'NativeRendererGpu')


def selects(expression, traits):
    """Whether a VSTest filter takes a test with these traits. A trait can have several values, and != means none of them."""
    terms = re.sub(r'(\w+)(!?=)(\w+)', lambda term: str((term[3] in traits[term[1]]) == (term[2] == '=')), expression)
    return eval(terms.replace('&', ' and ').replace('|', ' or '), {'__builtins__': {}})


class NativeTestsRunOnce(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='product-native-')
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)

    def solutions(self, *options):
        folder = Path(tempfile.mkdtemp(dir=self.folder))
        arguments = PLANNER['argument_parser']().parse_args(['true', '[]', '--solutions', str(folder), *options])
        plan = PLANNER['plan'](arguments, self.repository)
        written = {path.stem: {(folder / item.attrib['Path']).resolve().relative_to(ROOT).as_posix()
                               for item in ET.parse(path).iter('Project')} for path in folder.glob('*-*.slnx')}
        return plan, written

    def run_mode(self, mode, suite, *solutions, red=''):
        """The filter that each solution got from the test script, and how the script ended."""
        work = Path(tempfile.mkdtemp(dir=self.folder))
        (work / 'obj/ci-product').mkdir(parents=True)
        for name in solutions:
            (work / f'obj/ci-product/{suite}-{name}.slnx').touch()
        (work / 'obj/ci-product/selection.json').write_text(json.dumps({'test_roots': ['A/A.csproj'], 'arm64_test_roots': ['A/A.csproj']}))
        tools = work / 'tools'
        tools.mkdir()
        (tools / 'dotnet').write_text('#!/bin/sh\nprintf "%s\\n" "$@" -- >> "$CALLS"\ncase "$2" in *-"$RED".slnx) exit 1 ;; esac\n')
        (tools / 'python3').write_text('#!/bin/sh\nexit 0\n')
        for tool in tools.iterdir():
            tool.chmod(0o755)
        environment = {**os.environ, 'PATH': f"{tools}{os.pathsep}{os.environ['PATH']}", 'RUNNER_TEMP': str(work),
                       'CALLS': str(work / 'calls'), 'RED': red}
        status = subprocess.run(['bash', str(ROOT / 'scripts/ci-product-test.sh'), mode], cwd=work, env=environment).returncode
        calls = [call.splitlines() for call in (work / 'calls').read_text().split('--\n') if call]
        return {Path(call[1]).stem.rpartition('-')[2]: call[call.index('--filter') + 1] for call in calls}, status

    @classmethod
    def setUpClass(cls):
        cls.repository = PLANNER['read_repository']()

    def test_only_registered_projects_of_a_run_with_a_native_library_are_covered(self):
        whole, _ = self.solutions()
        count = len(whole['test_parts'])
        for part, options, name in [*((f'{index}/{count}', ['--test-part', f'{index}/{count}'], 'tests') for index in whole['test_parts']),
                                    ('arm64', [], 'arm64-tests')]:
            with self.subTest(part=part):
                plan, plain = self.solutions(*options)
                _, covered = self.solutions(*options, '--native-covered')
                roots = set(plan['test_roots' if name == 'tests' else 'arm64_test_roots'])
                registered = roots & self.repository.native_projects
                self.assertEqual((roots, None), (plain.get(f'{name}-default'), plain.get(f'{name}-covered')))
                self.assertEqual((roots - registered or None, registered or None),
                                 (covered.get(f'{name}-default'), covered.get(f'{name}-covered')))

    def test_a_covered_project_leaves_out_what_the_native_filter_takes_and_no_other_test(self):
        for mode, suite in (('product', 'tests'), ('arm64', 'arm64-tests')):
            filters, status = self.run_mode(mode, suite, 'default', 'covered')
            self.assertEqual(0, status)
            for chosen in itertools.product((False, True), repeat=len(CATEGORIES) + len(FIXTURES)):
                traits = {'Category': {name for name, has in zip(CATEGORIES, chosen) if has},
                          **{name: {'Required'} if has else set() for name, has in zip(FIXTURES, chosen[len(CATEGORIES):])}}
                with self.subTest(mode=mode, **traits):
                    everywhere = not traits['Category'] & {'LiveSocket', 'Diagnostic'} and not traits['NativeRendererGpu']
                    native = selects(NATIVE['NATIVE_FILTER'], traits)
                    self.assertEqual(everywhere, selects(filters['default'], traits))
                    self.assertEqual(everywhere and not native, selects(filters['covered'], traits))

    def test_a_red_solution_hides_no_other_and_fails_the_job(self):
        for red in ('covered', 'default'):
            filters, status = self.run_mode('product', 'tests', 'default', 'covered', red=red)
            self.assertEqual({'default', 'covered'}, filters.keys())
            self.assertNotEqual(0, status)

    def test_a_job_relies_on_the_native_jobs_only_after_the_library_of_its_platform(self):
        for job, library in (('product-tests', 'native-build-linux-x64'), ('water-arm64', 'native-build-linux-arm64')):
            text = WORKFLOW.split(f'\n  {job}:\n', 1)[1].split('\n\n  ', 1)[0]
            self.assertIn(library, re.search(r'^    needs: \[(.+)\]$', text, re.M)[1].split(', '))
            self.assertEqual([f"${{{{ needs.{library}.result == 'success' }}}}"],
                             re.findall(r'^ +(?:native-covered|NATIVE_COVERED): (.+)$', text, re.M))


if __name__ == '__main__':
    unittest.main()
