#!/usr/bin/env python3
"""Exercise the prior verdict lookup with owned GitHub API responses."""

import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from textwrap import dedent
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'scripts/ci-prior-pr-verdict.py'
HEAD = 'a' * 40
OTHER_HEAD = 'b' * 40
REPO = 'APKiwiOrg/KhaozEngine'
WORKFLOW = '.github/workflows/product-ci.yml'
CURRENT = 999
PR = 2089


def run(run_id, *, day=1, number=PR, head=HEAD, status='completed', attempt=1, conclusion='success', kind='test'):
    return dict(id=run_id, path=WORKFLOW, event='pull_request', run_attempt=attempt,
                display_title=f'Product CI pull request {PR if number is None else number} / {kind}',
                created_at=f'2026-12-{day:02d}T00:00:00Z', head_sha=head, status=status, conclusion=conclusion,
                pull_requests=[] if number is None else [dict(number=number)])


def verdict(run_id, conclusion, *, attempt=1):
    return dict(id=run_id + 100 * attempt, name='CI passed', run_id=run_id, run_attempt=attempt,
                head_sha=HEAD, status='completed', conclusion=conclusion)


def release(run_id, *, gpu='skipped', terrain='skipped', tooling='skipped', prerequisites='success', attempt=1):
    checks = {'Check release prerequisites': prerequisites, 'GPU': gpu, 'Terrain format': terrain,
              'Tooling validation': tooling}
    return {**verdict(run_id, 'failure' if 'failure' in checks.values() else 'success', attempt=attempt),
            'id': run_id + 100 * attempt + 50,
            'name': 'Test: released validation lanes',
            'steps': [dict(name=name, status='completed', conclusion=result) for name, result in checks.items()]}


class PriorVerdictTests(unittest.TestCase):
    def lookup(self, runs, jobs, *, unavailable=None, publishing_attempt=None, after_jobs=None, current=CURRENT,
               publishing_action='unlabeled'):
        with tempfile.TemporaryDirectory() as directory:
            home = Path(directory)
            fake = home / 'gh'
            fake.write_text('''#!/usr/bin/env python3
import json
import os
from pathlib import Path
import sys
from urllib.parse import parse_qs

endpoint, _, query = sys.argv[-1].partition('?')
fixture_path = Path(os.environ['FIXTURE'])
fixture = json.loads(fixture_path.read_text())
jobs_read = fixture_path.with_name('jobs-read')
if jobs_read.exists() and f'{endpoint}:after-jobs' in fixture:
    endpoint += ':after-jobs'
if endpoint not in fixture:
    sys.exit(1)
pages = fixture[endpoint]
if endpoint.endswith('/jobs'):
    jobs_read.touch()
if status := parse_qs(query).get('status'):
    rows = [row for row in pages[0]['workflow_runs'] if row['status'] in status]
    pages = [dict(total_count=len(rows), workflow_runs=rows)]
print(json.dumps(pages))
''')
            fake.chmod(0o755)
            prefix = f'repos/{REPO}/actions'
            listing = f'{prefix}/workflows/product-ci.yml/runs'
            stages = {listing: [dict(total_count=len(runs), workflow_runs=runs)]}
            if after_jobs is not None:
                stages[f'{listing}:after-jobs'] = [dict(total_count=len(after_jobs), workflow_runs=after_jobs)]
            for (run_id, attempt), entries in jobs.items():
                stages[f'{prefix}/runs/{run_id}/attempts/{attempt}/jobs'] = [dict(total_count=len(entries), jobs=entries)]
                run_jobs = stages.setdefault(f'{prefix}/runs/{run_id}/jobs', [dict(total_count=0, jobs=[])])[0]
                run_jobs['jobs'].extend(entries)
                run_jobs['total_count'] += len(entries)
            if unavailable:
                del stages[f'{prefix}/{unavailable}']
            fixture = home / 'fixture.json'
            fixture.write_text(json.dumps(stages))
            env = dict(os.environ, PATH=f'{home}{os.pathsep}{os.environ["PATH"]}', FIXTURE=str(fixture),
                       GITHUB_REPOSITORY=REPO)
            if publishing_attempt is not None:
                workflow = (ROOT / '.github/workflows/product-ci.yml').read_text().split('\n  ci-passed:\n', 1)[1]
                steps = re.split(r'^ {6}- ', workflow, flags=re.M)[1:]
                by_id = {match[1]: step for step in steps
                         if (match := re.search(r'^ *id:\s*([\w-]+)\s*$', step, flags=re.M))}
                published = by_id['publish-verdict']
                needs = re.search(r'\bneeds:\s*(?:[>|][-+]?\s*)?\$\{\{\s*steps\s*\.\s*([\w-]+)\s*'
                                  r'\.\s*outputs\s*\.\s*([\w-]+)\s*\}\}',
                                  published)
                self.assertIsNotNone(needs)
                step = by_id[needs[1]]
                commands = dedent(re.search(r'^ {8}run: \|[-+]?\s*\n((?: {10}.*\n)+)', step, flags=re.M)[1])
                output = home / 'output'
                selected = json.dumps({'tooling-pr': {'result': 'success'}}, indent=2)
                result = subprocess.run(['bash', '-e', '-c', commands], cwd=ROOT, capture_output=True, text=True,
                                        env=dict(env, EVENT_ACTION=publishing_action, GITHUB_RUN_ID=str(current), GITHUB_OUTPUT=str(output),
                                                 GITHUB_RUN_ATTEMPT=str(publishing_attempt), PR_NUMBER=str(PR),
                                                 PR_HEAD=HEAD, NEEDS=selected))
                self.assertEqual(result.returncode, 0, result.stderr)
                outputs = dict(line.split('=', 1) for line in output.read_text().splitlines())
                return json.loads(outputs[needs[2]])
            return subprocess.run([sys.executable, '-B', str(SCRIPT), str(PR), HEAD, str(current)],
                                  cwd=ROOT, env=env, capture_output=True, text=True, check=False)

    def test_same_pr_same_head_completed_verdict_passes(self):
        for number in (PR, None):
            with self.subTest(number=number):
                result = self.lookup([run(10, number=number)], {(10, 1): [verdict(10, 'success')]})
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn(f'https://github.com/{REPO}/actions/runs/10', result.stdout)

    def test_missing_verdict_is_a_refusal(self):
        for runs in ([], [run(CURRENT)]):
            with self.subTest(runs=runs):
                self.assertEqual(self.lookup(runs, {}).returncode, 1)

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/pull/2089
    def test_overlapping_label_removals_can_both_carry_the_tested_head(self):
        tested = run(10)
        release_run = run(11, day=2, kind='release-product', status='in_progress', conclusion=None)
        carry_run = run(12, day=3, kind='carry', status='queued', conclusion=None)
        jobs = {(10, 1): [verdict(10, 'success')], (11, 1): [release(11, terrain='success')]}
        first = self.lookup([tested, release_run, carry_run], jobs, current=11)
        self.assertEqual(first.returncode, 0, first.stderr)

        # The lane finished and its aggregate failed while the other removal was in flight.
        jobs[(11, 1)].append(verdict(11, 'failure'))
        completed = {**release_run, 'status': 'completed', 'conclusion': 'failure'}
        second = self.lookup([tested, completed, carry_run], jobs, current=12)
        self.assertEqual(second.returncode, 0, second.stderr)

    def test_latest_selected_result_applies_to_each_lane(self):
        tested = run(10)
        product = run(11, day=2, kind='release-product', conclusion='failure')
        gpu = run(12, day=3, kind='release-gpu', conclusion='success')
        jobs = {(10, 1): [verdict(10, 'success')], (11, 1): [release(11, gpu='failure', terrain='failure')],
                (12, 1): [release(12, gpu='success')]}
        failed = self.lookup([tested, product, gpu], jobs)
        self.assertEqual(failed.returncode, 2, failed.stderr)
        self.assertIn('/actions/runs/11/attempts/1', failed.stderr)
        jobs[(11, 1)] = [release(11, gpu='failure', terrain='success')]
        passed = self.lookup([tested, product, gpu], jobs)
        self.assertEqual(passed.returncode, 0, passed.stderr)

    def test_released_lanes_cannot_replace_a_tested_product_verdict(self):
        runs = [run(10, conclusion='failure'), run(11, day=2, kind='release-gpu')]
        jobs = {(10, 1): [verdict(10, 'failure')],
                (11, 1): [release(11, gpu='success'), verdict(11, 'success')]}
        result = self.lookup(runs, jobs)
        self.assertEqual(result.returncode, 2, result.stderr)
        self.assertIn('/actions/runs/10/attempts/1', result.stderr)

    def test_release_retry_requires_current_or_reused_lane_evidence(self):
        release_run = run(11, day=2, kind='release-gpu', attempt=2, status='in_progress', conclusion=None)
        runs = [run(10), release_run]
        jobs = {(10, 1): [verdict(10, 'success')], (11, 1): [release(11, gpu='success')]}
        pending = self.lookup(runs, jobs)
        self.assertEqual(pending.returncode, 4, pending.stderr)

        publisher = {**verdict(11, None, attempt=2), 'status': 'in_progress', 'started_at': release_run['created_at']}
        jobs[(11, 2)] = [publisher]
        reused = self.lookup(runs, jobs)
        self.assertEqual(reused.returncode, 0, reused.stderr)

        jobs[(11, 2)].append(release(11, gpu='failure', attempt=2))
        failed = self.lookup(runs, jobs)
        self.assertEqual(failed.returncode, 2, failed.stderr)
        self.assertIn('/actions/runs/11/attempts/2', failed.stderr)

    def test_unfinished_run_blocks_a_carried_success(self):
        for day, status, number in ((2, 'in_progress', PR), (1, 'queued', None)):
            with self.subTest(day=day, status=status, number=number):
                runs = [run(10, day=1), run(9, day=day, status=status, number=number)]
                result = self.lookup(runs, {(10, 1): [verdict(10, 'success')]})
                self.assertEqual(result.returncode, 4, result.stderr)
                self.assertIn(f'https://github.com/{REPO}/actions/runs/9', result.stderr)

    def test_newer_non_success_cannot_be_masked_by_an_older_pass(self):
        runs = [run(10), run(11, day=2, attempt=2)]
        for conclusion in ('failure', 'cancelled', 'skipped'):
            with self.subTest(conclusion=conclusion):
                jobs = {(10, 1): [verdict(10, 'success')], (11, 2): [verdict(11, conclusion, attempt=2)]}
                self.assertEqual(self.lookup(runs, jobs).returncode, 2)

    def test_newest_completed_run_without_a_verdict_cannot_carry_an_older_pass(self):
        for conclusion, newest_jobs in (
                ('cancelled', []), ('success', []),
                ('success', [{**verdict(11, None, attempt=2), 'status': 'in_progress'}]),
                ('success', [verdict(11, 'success', attempt=2),
                             {**verdict(11, 'success', attempt=2), 'id': 212}])):
            with self.subTest(conclusion=conclusion, newest_jobs=newest_jobs):
                runs = [run(10), run(11, day=2, attempt=2, conclusion=conclusion)]
                jobs = {(10, 1): [verdict(10, 'success')], (11, 2): newest_jobs}
                result = self.lookup(runs, jobs)
                self.assertEqual(result.returncode, 2)
                self.assertIn('/actions/runs/11/attempts/2', result.stderr)

    def test_newer_failed_run_cannot_carry_its_own_green_job(self):
        result = self.lookup([run(11, conclusion='failure')], {(11, 1): [verdict(11, 'success')]})
        self.assertEqual(result.returncode, 2)
        self.assertIn('/actions/runs/11/attempts/1', result.stderr)

    def test_publishing_attempt_rechecks_after_a_prior_lookup_passed(self):
        jobs = {(10, 1): [verdict(10, 'success')]}
        self.assertEqual(self.lookup([run(10)], jobs).returncode, 0)
        jobs[(11, 1)] = [verdict(11, 'failure')]
        for attempt in (1, 2):
            with self.subTest(attempt=attempt):
                runs = [run(10), run(11, day=2, conclusion='failure'), run(CURRENT, day=3, status='in_progress')]
                needs = self.lookup(runs, jobs, publishing_attempt=attempt)
                self.assertEqual(needs['prior-verdict']['result'], 'failure')
                self.assertEqual(needs['tooling-pr']['result'], 'success')

    def test_tested_run_publishes_selected_results_as_one_output(self):
        needs = self.lookup([], {}, publishing_attempt=1, publishing_action='synchronize')
        self.assertEqual(needs, {'tooling-pr': {'result': 'success'}})

    def test_uses_the_newest_finished_tested_verdict(self):
        runs = [run(10), run(11, day=2), run(CURRENT, day=3, status='in_progress')]
        jobs = {(10, 1): [verdict(10, 'failure')], (11, 1): [verdict(11, 'success')]}
        result = self.lookup(runs, jobs)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn(f'https://github.com/{REPO}/actions/runs/11', result.stdout)

    def test_run_changes_during_the_verdict_read_refuse_the_carry(self):
        prior = run(11, day=2)
        jobs = {(11, 1): [verdict(11, 'success')]}
        for case, refreshed, status, refused_run in (
                ('retry started', [run(11, day=2, attempt=2, status='in_progress', conclusion=None)], 4, 11),
                ('retry finished', [run(11, day=2, attempt=2)], 2, 11),
                ('conclusion changed', [run(11, day=2, conclusion='failure')], 2, 11),
                ('newer run finished', [prior, run(12, day=3)], 2, 11),
                ('older run started retry', [prior, run(10, attempt=2, status='queued', conclusion=None)], 4, 10),
                ('selected run disappeared', [], 2, 11)):
            with self.subTest(case=case):
                result = self.lookup([prior], jobs, after_jobs=refreshed)
                self.assertEqual(result.returncode, status, result.stdout + result.stderr)
                self.assertIn(f'https://github.com/{REPO}/actions/runs/{refused_run}', result.stderr)

    def test_malformed_pr_association_refuses_the_listing(self):
        prior = run(11, day=2)
        jobs = {(11, 1): [verdict(11, 'success')]}
        for number in ('2089', True, 0, -PR, float(PR)):
            hidden = run(12, day=3, number=number, status='in_progress', conclusion=None)
            for stage in ('first read', 'refresh'):
                with self.subTest(number=number, stage=stage):
                    if stage == 'first read':
                        result = self.lookup([prior, hidden], jobs)
                    else:
                        result = self.lookup([prior], jobs, after_jobs=[prior, hidden])
                    self.assertEqual(result.returncode, 3, result.stdout + result.stderr)

    def test_ignores_other_prs_and_heads(self):
        runs = [run(10), run(11, day=2, number=PR + 1, status='in_progress'),
                run(12, day=3, head=OTHER_HEAD, number=None, status='queued')]
        result = self.lookup(runs, {(10, 1): [verdict(10, 'success')]})
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_api_failure_refuses_even_with_an_older_pass(self):
        runs = [run(10), run(11, day=2)]
        jobs = {(10, 1): [verdict(10, 'success')], (11, 1): [verdict(11, 'failure')]}
        for endpoint in ('workflows/product-ci.yml/runs', 'runs/11/attempts/1/jobs'):
            with self.subTest(endpoint=endpoint):
                self.assertEqual(self.lookup(runs, jobs, unavailable=endpoint).returncode, 3)


if __name__ == '__main__':
    unittest.main()
