#!/usr/bin/env python3
"""Check that the proposed test weights hold neither the wait for other tests nor the speed of the machine."""
from pathlib import Path
import runpy
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
module = runpy.run_path(str(ROOT / 'scripts/ci-test-weights.py'))
processor_seconds, read_runs, solve = module['processor_seconds'], module['read_runs'], module['solve']
START = '2026-01-01T00:00:'


def trx(project, cases):
    """The cases are pairs of an end second and a length."""
    results = ''.join(f'<UnitTestResult testId="{i}" outcome="Passed" endTime="{START}{end:010.7f}+00:00" duration="00:00:{length:010.7f}" />'
                      for i, (end, length) in enumerate(cases))
    return ('<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
            f'<Results>{results}<UnitTestResult testId="x" outcome="NotExecuted" /></Results>'
            f'<TestDefinitions><UnitTest storage="/w/bin/release/{project}.dll" /></TestDefinitions></TestRun>')


class TestWeightTests(unittest.TestCase):
    def test_a_test_that_shares_a_processor_costs_only_its_share(self):
        alone = processor_seconds([('a', 0, 10)])
        self.assertAlmostEqual(alone['a'], 10)
        crowded = processor_seconds([('a', 0, 10)] * 6 + [('b', 0, 10)] * 2)
        self.assertAlmostEqual(crowded['a'], 30)
        self.assertAlmostEqual(crowded['b'], 10)

    def test_the_cost_of_a_project_is_the_same_on_a_fast_and_on_a_slow_machine(self):
        costs = {'a': 100, 'b': 300, 'c': 50, 'd': 200}
        slowness = {'one/1': 1.0, 'one/2': 1.5, 'two/1': 0.8, 'two/2': 1.0, 'two/3': 1.2}
        split = {'one/1': 'ab', 'one/2': 'cd', 'two/1': 'ac', 'two/2': 'b', 'two/3': 'd'}
        found, slow = solve({part: {project: costs[project] * slowness[part] for project in split[part]} for part in split})
        for project, cost in costs.items():
            self.assertAlmostEqual(found[project], cost, places=4)
        for part, factor in slowness.items():
            self.assertAlmostEqual(slow[part], factor, places=6)

    def test_refuses_runs_that_cannot_tell_cost_from_speed(self):
        one = {'one/1': {'a': 10, 'b': 20}, 'one/2': {'c': 30}}
        same_split = one | {'two/1': {'a': 11, 'b': 22}, 'two/2': {'c': 60}}
        for parts in (one, same_split):
            with self.subTest(parts=len(parts)), self.assertRaises(ValueError):
                solve(parts)

    def test_a_part_that_shares_no_project_is_left_out(self):
        costs, slowness = solve({'one/1': {'a': 10}, 'two/1': {'a': 10, 'b': 20}, 'two/2': {'alone': 40}})
        self.assertEqual(costs.keys(), {'a', 'b'})
        self.assertNotIn('two/2', slowness)

    def test_reads_the_product_parts_of_a_downloaded_run_and_no_other_archive(self):
        with tempfile.TemporaryDirectory(prefix='test-weights-') as temporary:
            run = Path(temporary) / '100'
            for folder, project, length in (('product-ci-linux-x64-1', 'engine.tests', 40), ('product-ci-linux-x64-1', 'map.tests', 35),
                                            ('product-ci-linux-x64-1', 'small.tests', 5), ('product-ci-linux-x64-2', 'map.tests', 35),
                                            ('product-ci-linux-x64', 'sql.tests', 40), ('vulkan-render-faults-1', 'render.tests', 40)):
                (run / folder).mkdir(parents=True, exist_ok=True)
                (run / folder / f'{project}.trx').write_text(trx(project, [(50, length)]))
            first, second = (f'100/product-ci-linux-x64-{part}' for part in (1, 2))
            self.assertEqual({first: {'engine.tests', 'map.tests'}, second: {'map.tests'}},
                             {part: set(seconds) for part, seconds in read_runs([run]).items()})
            self.assertAlmostEqual(read_runs([run])[first]['engine.tests'], 40, places=4)
            self.assertEqual({first: {'engine.tests'}}, {part: set(seconds) for part, seconds in read_runs([run], {'map.tests'}).items()})
            with self.assertRaises(ValueError):
                read_runs([run / 'vulkan-render-faults-1'])


if __name__ == '__main__':
    unittest.main()
