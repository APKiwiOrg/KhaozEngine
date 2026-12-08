#!/usr/bin/env python3
"""Exercise the prior verdict lookup with owned GitHub API responses."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'scripts/ci-prior-pr-verdict.py'
HEAD = 'a' * 40
OTHER_HEAD = 'b' * 40
BASE = 'c' * 40
MERGE = 'd' * 40
REPO = 'APKiwiOrg/KhaozEngine'
WORKFLOW = 'product-ci.yml'
CURRENT = 999
PR = 2089
CHECKOUT_STEP = 'Run actions/checkout@' + 'e' * 40
SCOPE_STEP = 'Run ./.github/actions/native-ci-scope'
STANDALONE_VERDICTS = (
    ('foliage-conformance.yml', 'Foliage conformance passed'),
    ('windows-console.yml', 'Windows console regression passed'),
)


def run(run_id, *, day=1, number=PR, head=HEAD, status='completed', attempt=1, conclusion='success',
        workflow=WORKFLOW, base=BASE):
    return dict(id=run_id, path=f'.github/workflows/{workflow}', event='pull_request', run_attempt=attempt,
                created_at=f'2026-12-{day:02d}T00:00:00Z', head_sha=head, status=status, conclusion=conclusion,
                pull_requests=[] if number is None else [dict(number=number, base=dict(sha=base), head=dict(sha=head))])


def verdict(run_id, conclusion, *, attempt=1, name='CI passed'):
    return dict(id=run_id + 100, name=name, run_id=run_id, run_attempt=attempt,
                head_sha=HEAD, status='completed', conclusion=conclusion)


def scope(run_id, *, conclusion='success', action='success'):
    return {**verdict(run_id, conclusion, name='Scope'), 'id': run_id + 200, 'steps': [
        dict(number=2, name=CHECKOUT_STEP, status='completed', conclusion='success'),
        dict(number=3, name=SCOPE_STEP, status='completed', conclusion=action),
    ]}


def checkout_log(commit):
    return ''.join(f'2026-12-01T00:00:00Z {line}\n' for line in (
        f'##[group]{CHECKOUT_STEP}',
        f'Syncing repository: {REPO}',
        '[command]/usr/bin/git log -1 --format=%H',
        commit,
        f'##[group]{SCOPE_STEP}',
    ))


class PriorVerdictTests(unittest.TestCase):
    def lookup(self, runs, jobs, *, unavailable=None, publishing_attempt=None, after_jobs=None, workflow=WORKFLOW,
               logs=None):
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
if isinstance(pages, str):
    sys.stdout.write(pages)
    sys.exit(0)
if endpoint.endswith('/jobs'):
    jobs_read.touch()
if status := parse_qs(query).get('status'):
    rows = [row for row in pages[0]['workflow_runs'] if row['status'] in status]
    pages = [dict(total_count=len(rows), workflow_runs=rows)]
print(json.dumps(pages))
''')
            fake.chmod(0o755)
            prefix = f'repos/{REPO}/actions'
            listing = f'{prefix}/workflows/{workflow}/runs'
            stages = {listing: [dict(total_count=len(runs), workflow_runs=runs)]}
            if after_jobs is not None:
                stages[f'{listing}:after-jobs'] = [dict(total_count=len(after_jobs), workflow_runs=after_jobs)]
            for (run_id, attempt), entries in jobs.items():
                stages[f'{prefix}/runs/{run_id}/attempts/{attempt}/jobs'] = [dict(total_count=len(entries), jobs=entries)]
            for job_id, log in (logs or {}).items():
                stages[f'{prefix}/jobs/{job_id}/logs'] = log
            if unavailable:
                del stages[f'{prefix}/{unavailable}']
            fixture = home / 'fixture.json'
            fixture.write_text(json.dumps(stages))
            env = dict(os.environ, PATH=f'{home}{os.pathsep}{os.environ["PATH"]}', FIXTURE=str(fixture),
                       GITHUB_REPOSITORY=REPO, PR_BASE=BASE, GITHUB_SHA=MERGE)
            if publishing_attempt is not None:
                workflow = (ROOT / '.github/workflows/product-ci.yml').read_text().split('\n  ci-passed:\n', 1)[1]
                marker = '      - name: Evaluate carried verdict\n'
                self.assertIn(marker, workflow)
                step = workflow.split(marker, 1)[1].split('\n      - ', 1)[0]
                self.assertIn('if: github.event.action == \'unlabeled\'', step)
                self.assertIn("needs: ${{ github.event.action != 'unlabeled' && toJSON(needs) || steps.carried-verdict.outputs.needs }}", workflow)
                body = step.split('        run: |\n', 1)[1]
                commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
                output = home / 'output'
                result = subprocess.run(['bash', '-e', '-c', commands], cwd=ROOT, capture_output=True, text=True,
                                        env=dict(env, GITHUB_RUN_ID=str(CURRENT), GITHUB_OUTPUT=str(output),
                                                 GITHUB_RUN_ATTEMPT=str(publishing_attempt), PR_NUMBER=str(PR),
                                                 PR_HEAD=HEAD, NEEDS='{"tooling-pr":{"result":"success"}}'))
                self.assertEqual(result.returncode, 0, result.stderr)
                return json.loads(output.read_text().removeprefix('needs='))
            options = ['--workflow', workflow] if workflow != WORKFLOW else []
            return subprocess.run([sys.executable, '-B', str(SCRIPT), str(PR), HEAD, str(CURRENT), *options],
                                  cwd=ROOT, env=env, capture_output=True, text=True, check=False)

    def test_same_pr_same_head_completed_verdict_passes(self):
        for number, workflow, name in (
                (PR, WORKFLOW, 'CI passed'),
                (None, WORKFLOW, 'CI passed'),
                *((PR, workflow, name) for workflow, name in STANDALONE_VERDICTS)):
            with self.subTest(number=number, workflow=workflow):
                scope_job = scope(10)
                result = self.lookup([run(10, number=number, workflow=workflow)],
                                     {(10, 1): [verdict(10, 'success', name=name), scope_job]},
                                     workflow=workflow, logs={scope_job['id']: checkout_log(MERGE)})
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn(f'https://github.com/{REPO}/actions/runs/10', result.stdout)

    # Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2145
    def test_standalone_verdict_requires_the_scoped_checkout(self):
        for workflow, name in STANDALONE_VERDICTS:
            for case, association, scope_job, observed_checkout, status in (
                    ('missing PR', {'number': None}, scope(10), MERGE, 1),
                    ('different base', {'base': 'f' * 40}, scope(10), MERGE, 1),
                    ('different checkout', {}, scope(10), 'f' * 40, 2),
                    ('held run', {}, scope(10, conclusion='skipped'), MERGE, 2),
                    ('carried run', {}, scope(10, action='skipped'), MERGE, 2)):
                with self.subTest(workflow=workflow, case=case):
                    result = self.lookup([run(10, workflow=workflow, **association)],
                                         {(10, 1): [scope_job, verdict(10, 'success', name=name)]},
                                         workflow=workflow, logs={scope_job['id']: checkout_log(observed_checkout)})
                    self.assertEqual(result.returncode, status, result.stdout + result.stderr)

    def test_missing_verdict_is_a_refusal(self):
        for runs in ([], [run(CURRENT)]):
            with self.subTest(runs=runs):
                self.assertEqual(self.lookup(runs, {}).returncode, 1)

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
                             {**verdict(11, 'success', attempt=2), 'id': 211}])):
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

    def test_uses_the_newest_finished_carried_verdict(self):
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
