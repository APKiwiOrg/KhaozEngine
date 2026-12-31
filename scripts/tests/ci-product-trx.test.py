#!/usr/bin/env python3
"""Check that Product CI recognises VSTest storage names and enforces its test roster."""
from contextlib import redirect_stdout
import io
from pathlib import Path
import runpy
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
validate = runpy.run_path(str(ROOT / 'scripts/ci-product-trx.py'))['validate']


class ProductTrxTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='product-trx-')
        self.addCleanup(temporary.cleanup)
        self.result = Path(temporary.name) / 'suite.trx'
        self.printed = self.enterContext(redirect_stdout(io.StringIO()))

    def write_result(self, assembly='engine.tests', *, path=None, total=1, executed=1, times=''):
        (path or self.result).write_text(
            '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">' + times +
            f'<TestDefinitions><UnitTest storage="bin/release/{assembly}.dll" /></TestDefinitions>'
            f'<ResultSummary><Counters total="{total}" executed="{executed}" passed="{executed}" failed="0" /></ResultSummary>'
            '</TestRun>'
        )

    def test_accepts_vstest_lowercase_storage_for_the_expected_assembly(self):
        self.write_result()
        validate([self.result], {'Engine.Tests'}, require_all=True)

    def test_refuses_case_collisions_before_reading_results(self):
        def read_result():
            self.fail('A case collision must be refused before reading results')

        with self.assertRaises(ValueError):
            validate(iter(read_result, None), {'Engine.Tests', 'engine.tests'}, require_all=True)

    def test_refuses_an_unexpected_assembly_alongside_the_complete_roster(self):
        self.write_result()
        unexpected = self.result.with_name('extra.trx')
        self.write_result('extra.tests', path=unexpected)
        with self.assertRaises(ValueError):
            validate([self.result, unexpected], {'Engine.Tests'}, require_all=True)

    def test_refuses_a_missing_assembly_when_all_reported_assemblies_are_expected(self):
        self.write_result()
        with self.assertRaises(ValueError):
            validate([self.result], {'Engine.Tests', 'Other.Tests'}, require_all=True)

    def test_refuses_empty_or_wholly_skipped_suites(self):
        for total in (0, 1):
            with self.subTest(total=total):
                self.write_result(total=total, executed=0)
                with self.assertRaises(ValueError):
                    validate([self.result], {'Engine.Tests'}, require_all=False)

    def test_preserves_the_skip_policy_for_each_mode(self):
        self.write_result(total=2, executed=1)
        validate([self.result], {'Engine.Tests'}, require_all=False)
        with self.assertRaises(ValueError):
            validate([self.result], {'Engine.Tests'}, require_all=True)

    def test_lists_the_project_that_ran_longest_first_and_never_refuses_a_time(self):
        def ran(start, finish):
            return f'<Times start="2026-12-29T{start}+00:00" finish="2026-12-29T{finish}+00:00" />'

        names = {'Quick.Tests': ran('23:59:00.0454188', '23:59:30.0454188'), 'Slow.Tests': ran('10:00:00.0000000', '10:12:30.0000000'),
                 'Untimed.Tests': '', 'Unread.Tests': '<Times start="soon" finish="later" />'}
        paths = []
        for name, times in names.items():
            paths.append(self.result.with_name(f'{name}.trx'))
            self.write_result(name.lower(), path=paths[-1], times=times)
        validate(paths, set(names), require_all=True)
        rows = [line.split() for line in self.printed.getvalue().splitlines()]
        self.assertEqual([('12.5', 'Slow.Tests:'), ('0.5', 'Quick.Tests:')], [(row[0], row[2]) for row in rows[:2]])
        self.assertEqual({'Untimed.Tests:', 'Unread.Tests:'}, {row[2] for row in rows[2:]})

    def test_lists_the_projects_before_a_refusal(self):
        self.write_result(total=2, executed=1)
        with self.assertRaises(ValueError):
            validate([self.result], {'Engine.Tests'}, require_all=True)
        self.assertIn('Engine.Tests', self.printed.getvalue())

    def test_refuses_a_theory_whose_rows_only_the_run_knows(self):
        def suite(*results):
            tests = ''.join(f'<UnitTest id="{test}" storage="bin/release/engine.tests.dll">'
                            f'<TestMethod className="Engine.Theory" name="{test}" /></UnitTest>' for test in ('Rows', 'Late'))
            self.result.write_text(
                '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
                f'<Results>{"".join(f"""<UnitTestResult testId="{test}" />""" for test in results)}</Results>'
                f'<TestDefinitions>{tests}</TestDefinitions><ResultSummary>'
                f'<Counters total="{len(results)}" executed="{len(results)}" passed="{len(results)}" failed="0" />'
                '</ResultSummary></TestRun>')
            validate([self.result], {'Engine.Tests'}, require_all=True)

        suite('Rows', 'Late')
        with self.assertRaises(ValueError) as refused:
            suite('Rows', 'Late', 'Late', 'Late')
        self.assertIn('Engine.Theory.Late has 3', str(refused.exception))
        self.assertNotIn('Engine.Theory.Rows', str(refused.exception))


if __name__ == '__main__':
    unittest.main()
