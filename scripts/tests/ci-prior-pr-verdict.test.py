#!/usr/bin/env python3
"""Exercise the prior verdict lookup with owned GitHub API responses."""

from itertools import count
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import textwrap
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
GROUP_HEAD = '1' * 40
TREE = '2' * 40
OTHER_TREE = '3' * 40
QUEUE_REF = f'refs/heads/gh-readonly-queue/main/pr-{PR}-{BASE}'
PRODUCT_SCOPE_STEP = 'Resolve build and test roots'
OUTPUT_JOB = 'Build: product test output'
METAL_OUTPUT_JOB = 'Build: Metal test output'
PLANNER = runpy.run_path(str(ROOT / 'scripts/ci-product-build.py'))
FULL_PARTS = PLANNER['full_test_parts']()
WINDOWS_PARTS = PLANNER['full_windows_test_parts']()
REPOSITORY = dict(id=1, full_name=REPO)
FORK = dict(id=2, full_name='someone/KhaozEngine')


def run(run_id, *, day=1, number=PR, head=HEAD, status='completed', attempt=1, conclusion='success',
        workflow=WORKFLOW, base=BASE):
    return dict(id=run_id, path=f'.github/workflows/{workflow}', event='pull_request', run_attempt=attempt,
                created_at=f'2026-12-{day:02d}T00:00:00Z', head_sha=head, status=status, conclusion=conclusion,
                repository=REPOSITORY, head_repository=REPOSITORY,
                pull_requests=[] if number is None else [dict(number=number, base=dict(sha=base), head=dict(sha=head))])


def verdict(run_id, conclusion, *, attempt=1, name='CI passed'):
    return dict(id=run_id + 100, name=name, run_id=run_id, run_attempt=attempt,
                head_sha=HEAD, status='completed', conclusion=conclusion)


def scope(run_id, *, conclusion='success', action='success', step=SCOPE_STEP, attempt=1):
    return {**verdict(run_id, conclusion, name='Scope', attempt=attempt), 'id': run_id + 200, 'steps': [
        dict(number=2, name=CHECKOUT_STEP, status='completed', conclusion='success'),
        dict(number=3, name=step, status='completed', conclusion=action),
    ]}


def checkout_log(commit):
    return ''.join(f'2026-12-01T00:00:00Z {line}\n' for line in (
        f'##[group]{CHECKOUT_STEP}',
        f'Syncing repository: {REPO}',
        '[command]/usr/bin/git log -1 --format=%H',
        commit,
        f'##[group]Run python3 -B scripts/check-shader-package-graph.py',
    ))


JOB_IDS = count(1000)


def job(run_id, name, conclusion='success', *, attempt=1):
    return {**verdict(run_id, conclusion, name=name, attempt=attempt), 'id': next(JOB_IDS)}


def product_jobs(run_id, *, attempt=1, parts=(1, 2, 3)):
    return [scope(run_id, step=PRODUCT_SCOPE_STEP, attempt=attempt),
            job(run_id, 'Linux x64 product', attempt=attempt),
            job(run_id, OUTPUT_JOB, 'success' if len(parts) > 1 else 'skipped', attempt=attempt),
            *(job(run_id, f'Test: product ({part})', attempt=attempt) for part in parts),
            job(run_id, 'Build: Windows product test output', attempt=attempt),
            *(job(run_id, f'Test: product Windows ({part})', attempt=attempt) for part in WINDOWS_PARTS),
            job(run_id, 'GPU / select legs', attempt=attempt),
            job(run_id, 'GPU / ubuntu-latest / vulkan-native', attempt=attempt),
            job(run_id, 'GPU Metal / select legs', attempt=attempt),
            job(run_id, 'GPU Metal / macos-26 / metal-native', attempt=attempt),
            job(run_id, 'GPU / Build: Linux x64 native stage', 'skipped', attempt=attempt),
            job(run_id, 'Tooling validation / renderer (ubuntu-26.04)', attempt=attempt),
            job(run_id, 'Tooling validation macOS / renderer (macos-26)', attempt=attempt),
            verdict(run_id, 'success', attempt=attempt)]


def commit(sha, tree, parents=(BASE, HEAD)):
    return dict(sha=sha, tree=dict(sha=tree), parents=[dict(sha=parent) for parent in parents])


class PriorVerdictTests(unittest.TestCase):
    def lookup(self, runs, jobs, *, unavailable=None, publishing_attempt=None, after_jobs=None, workflow=WORKFLOW,
               logs=None, group=None):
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
            for endpoint, response in (group or {}).get('api', {}).items():
                stages[f'repos/{REPO}/{endpoint}'] = response
            if unavailable:
                del stages[f'repos/{REPO}/{unavailable}' if unavailable.startswith(('git/', 'pulls/'))
                           else f'{prefix}/{unavailable}']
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
            if group is not None:
                event = home / 'event.json'
                event.write_text(json.dumps(dict(action='checks_requested', merge_group=dict(
                    head_ref=group.get('head_ref', QUEUE_REF), head_sha=group['head'], base_sha=group['base']))))
                if group.get('step'):
                    text = (ROOT / '.github/workflows' / workflow).read_text()
                    marker = '      - name: Look up the PR run that passed this tree\n'
                    self.assertIn(marker, text)
                    step = text.split(marker, 1)[1].split('\n      - ', 1)[0]
                    self.assertIn("if: github.event_name == 'merge_group'", step)
                    scope_step = text.split('      - id: scope\n', 1)[1].split('\n', 1)[0]
                    self.assertEqual(scope_step.strip(), "if: steps.carry.outputs.reused != 'true'")
                    self.assertLess(text.index('      - id: scope\n'), text.index(marker))
                    body = step.split('        run: |\n', 1)[1]
                    commands = '\n'.join(line[10:] for line in body.splitlines() if line.startswith('          '))
                    output, summary = home / 'output', home / 'summary'
                    output.touch()
                    summary.touch()
                    result = subprocess.run(['bash', '-e', '-c', commands], cwd=ROOT, capture_output=True, text=True,
                                            env=dict(env, PR_BASE='', GITHUB_SHA='', GITHUB_EVENT_PATH=str(event),
                                                     GITHUB_RUN_ID=str(CURRENT), GITHUB_OUTPUT=str(output),
                                                     GITHUB_STEP_SUMMARY=str(summary), RUNNER_TEMP=str(home),
                                                     SCOPE_FULL=group['scope_full'], SCOPE_REASON=group['scope_reason']))
                    self.assertEqual(result.returncode, 0, result.stderr)
                    return dict(line.split('=', 1) for line in output.read_text().splitlines()), summary.read_text()
                arguments = ['--merge-group', str(event), '--routes', json.dumps(group.get('routes', [])),
                             '--tooling-suites', json.dumps(group['suites']),
                             '--scope-full', group['scope_full'], '--scope-reason', group['scope_reason'], str(CURRENT)]
                if workflow == WORKFLOW:
                    arguments += ['--product-test-parts', json.dumps(group['parts']),
                                  '--windows-test-parts', json.dumps(WINDOWS_PARTS if group['scope_full'] == 'true' else [1])]
                return subprocess.run([sys.executable, '-B', str(SCRIPT), *arguments, *options],
                                      cwd=group['checkout'], env=dict(env, PR_BASE='', GITHUB_SHA=''),
                                      capture_output=True, text=True, check=False)
            return subprocess.run([sys.executable, '-B', str(SCRIPT), str(PR), HEAD, str(CURRENT), *options],
                                  cwd=ROOT, env=env, capture_output=True, text=True, check=False)

    def group_lookup(self, *, runs=None, jobs=None, workflow=WORKFLOW, routes=('gpu', 'tooling'), pull_head=REPOSITORY,
                     checkout_tree=TREE, unavailable=None, after_jobs=None, head_ref=QUEUE_REF, step=False,
                     scope_full='false', scope_reason='3 files changed since the last passing run (1111111). Segments: render',
                     parts=(1,), suites=('renderer',), checkout=ROOT, base=BASE, head=GROUP_HEAD, merge=MERGE):
        name = dict(((WORKFLOW, 'CI passed'), *STANDALONE_VERDICTS))[workflow]
        if jobs is None:
            jobs = {(10, 1): product_jobs(10, parts=parts) if workflow == WORKFLOW
                    else [scope(10), verdict(10, 'success', name=name)]}
        scope_ids = [entry['id'] for entries in jobs.values() for entry in entries if entry['name'] == 'Scope']
        api = {f'pulls/{PR}': dict(number=PR, head=dict(sha=HEAD, repo=pull_head), base=dict(repo=REPOSITORY)),
               f'git/commits/{head}': commit(head, TREE),
               f'git/commits/{merge}': commit(merge, checkout_tree)}
        return self.lookup(runs if runs is not None else [run(10, workflow=workflow)], jobs, workflow=workflow,
                           logs={scope_id: checkout_log(merge) for scope_id in scope_ids}, unavailable=unavailable,
                           after_jobs=after_jobs,
                           group=dict(api=api, routes=list(routes), head_ref=head_ref, step=step, checkout=checkout, base=base, head=head,
                                      scope_full=scope_full, scope_reason=scope_reason, parts=parts, suites=suites))

    def test_merge_group_reuses_a_same_repository_run_of_the_same_tree(self):
        workflow_full = 'Full run: .github/workflows/product-ci.yml changes the workflow'
        no_mac_tooling = [entry for entry in product_jobs(10) if not entry['name'].startswith('Tooling validation macOS')]
        for workflow, routes, scope in ((WORKFLOW, ('gpu', 'tooling', 'nav'), {}), (WORKFLOW, (), dict(parts=())),
                                        (WORKFLOW, ('tooling',), dict(suites=('coverage',), jobs={(10, 1): no_mac_tooling})),
                                        (WORKFLOW, ('gpu',), dict(scope_full='true', scope_reason=workflow_full,
                                                                  parts=FULL_PARTS)),
                                        *((WORKFLOW, ('gpu',), dict(jobs={(10, 1): [
                                            *product_jobs(10), job(10, METAL_OUTPUT_JOB, result)]}))
                                          for result in ('success', 'skipped')),
                                        *((workflow, (), {}) for workflow, _ in STANDALONE_VERDICTS)):
            with self.subTest(workflow=workflow, routes=routes, scope=list(scope)):
                result = self.group_lookup(workflow=workflow, routes=routes, **scope)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(json.loads(result.stdout), dict(
                    run=10, attempt=1, tree=TREE, url=f'https://github.com/{REPO}/actions/runs/10/attempts/1',
                    routes=sorted(routes)))

    def test_merge_group_refuses_a_run_that_cannot_vouch_for_its_tree(self):
        def without(name, *, attempt=1):
            return [entry for entry in product_jobs(10, attempt=attempt) if entry['name'] != name]

        def replaced(name, replacement):
            return [replacement if entry['name'] == name else entry for entry in product_jobs(10)]

        held_gpu = [entry for entry in product_jobs(10) if not entry['name'].startswith('GPU / ')]
        for case, options, status in (
                ('fork pull request head', dict(pull_head=FORK), 2),
                ('fork run head', dict(runs=[{**run(10), 'head_repository': FORK}]), 2),
                ('other queue base', dict(head_ref=f'refs/heads/gh-readonly-queue/main/pr-{PR}-{"f" * 40}'), 3),
                ('latest attempt failed after an earlier pass',
                 dict(runs=[run(10, attempt=2, conclusion='failure')], jobs={(10, 2): product_jobs(10, attempt=2)}), 2),
                ('Scope from an older attempt',
                 dict(runs=[run(10, attempt=2)], jobs={(10, 2): [scope(10, step=PRODUCT_SCOPE_STEP),
                                                                 *without('Scope', attempt=2)]}), 2),
                ('failed CI passed', dict(jobs={(10, 1): replaced('CI passed', verdict(10, 'failure'))}), 2),
                ('failed Metal output with a green verdict', dict(jobs={(10, 1): [
                    *product_jobs(10), job(10, METAL_OUTPUT_JOB, 'failure')]}), 2),
                ('Metal output of an older attempt', dict(runs=[run(10, attempt=2)], jobs={(10, 2): [
                    *product_jobs(10, attempt=2), job(10, METAL_OUTPUT_JOB)]}), 2),
                *((f'red {name} beside the selected parts', dict(jobs={(10, 1): [*product_jobs(10), job(10, name, 'failure')]}), 2)
                  for name in ('Test: product (9)', 'Test: product Windows (9)')),
                ('missing CI passed', dict(jobs={(10, 1): without('CI passed')}), 2),
                ('failed Scope', dict(jobs={(10, 1): replaced('Scope', scope(10, conclusion='failure',
                                                                            step=PRODUCT_SCOPE_STEP))}), 2),
                ('missing Scope', dict(jobs={(10, 1): without('Scope')}), 2),
                ('tree mismatch with matching parents', dict(checkout_tree=OTHER_TREE), 2),
                ('base that the checkout does not have', dict(runs=[run(10, base='f' * 40)]), 3),
                ('no device tooling on a Mac', dict(jobs={(10, 1): without('Tooling validation macOS / renderer (macos-26)')}), 2),
                ('failed device tooling on a Mac', dict(jobs={(10, 1): replaced(
                    'Tooling validation macOS / renderer (macos-26)', job(10, 'Tooling validation macOS / renderer (macos-26)', 'failure'))}), 2),
                *((f'{wrapper} with its selection alone', dict(jobs={(10, 1): [
                    *(entry for entry in product_jobs(10) if not entry['name'].startswith(f'{wrapper} / ')),
                    *(job(10, f'{wrapper} / {helper}') for helper in helpers), job(10, f'{wrapper} / {skipped}', 'skipped')]}), 2)
                  for wrapper, helpers, skipped in (
                      ('Tooling validation macOS', ('select', 'renderer-result'), 'renderer (macos-26)'),
                      ('GPU Metal', ('select legs',), 'macos-26 / metal-native'),
                      ('GPU', ('select legs', 'Build: Linux x64 native stage'), 'ubuntu-latest / vulkan-native'))),
                ('tooling route without its suites', dict(suites=()), 2),
                ('held GPU route', dict(jobs={(10, 1): [*held_gpu, job(10, 'GPU', 'skipped')]}), 2),
                ('failed GPU route', dict(jobs={(10, 1): replaced(
                    'GPU Metal / macos-26 / metal-native', job(10, 'GPU Metal / macos-26 / metal-native', 'failure'))}), 2),
                ('held Metal call with passing Vulkan', dict(jobs={(10, 1): [
                    *(entry for entry in product_jobs(10) if not entry['name'].startswith('GPU Metal / ')),
                    job(10, 'GPU Metal', 'skipped')]}), 2),
                ('label removal without the product build', dict(jobs={(10, 1): without('Linux x64 product')}), 2),
                ('missing selected product part', dict(parts=(1, 2), jobs={(10, 1): without('Test: product (2)')}), 2),
                ('missing Windows part', dict(jobs={(10, 1): without('Test: product Windows (1)')}), 2),
                ('missing product compile', dict(parts=(1, 2), jobs={(10, 1): without(OUTPUT_JOB)}), 2),
                ('failed product compile', dict(parts=(1, 2), jobs={(10, 1): replaced(OUTPUT_JOB, job(10, OUTPUT_JOB, 'failure'))}), 2),
                ('newer run unfinished', dict(runs=[run(10), run(11, day=2, status='in_progress')]), 4),
                ('no run for the head', dict(runs=[]), 1),
                ('pull_request_target run', dict(runs=[{**run(10), 'event': 'pull_request_target'}]), 1),
                ('workflow_run run', dict(runs=[{**run(10), 'event': 'workflow_run'}]), 1),
                ('run of another workflow file', dict(runs=[run(10, workflow='cross-platform-gpu.yml')]), 1),
                ('group scope fell back to a full run',
                 dict(scope_full='true', scope_reason='Full run: no base commit to compare', parts=FULL_PARTS), 2),
                ('pull request unreadable', dict(unavailable=f'pulls/{PR}'), 3),
                ('group head unreadable', dict(unavailable=f'git/commits/{GROUP_HEAD}'), 3),
                ('checkout commit unreadable', dict(unavailable=f'git/commits/{MERGE}'), 3),
                ('job history unreadable', dict(unavailable='runs/10/attempts/1/jobs'), 3),
                ('run history unreadable', dict(unavailable='workflows/product-ci.yml/runs'), 3),
                ('newer run finished during the lookup', dict(after_jobs=[run(10), run(11, day=2)]), 2)):
            with self.subTest(case=case):
                result = self.group_lookup(**options)
                self.assertEqual(result.returncode, status, result.stdout + result.stderr)
                self.assertEqual(result.stdout, '')
                self.assertNotIn('::error', result.stderr)

    def test_a_stacked_pull_request_lands_on_its_own_run_but_not_on_the_abi_number_below_it(self):
        guard, number, notes = 'native/scripts/check-native-abi-bump.py', 'native/include/khaoz/khaoz_abi_version.h', 'docs/notes.txt'
        steps = (ROOT / '.github/workflows/product-ci.yml').read_text().split('\n  base-checks:\n', 1)[1].split('\n\n  ', 1)[0]
        check = textwrap.dedent(steps.split('        run: |\n', 1)[1])
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            environment = dict(os.environ, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_SYSTEM=os.devnull, LINUX_BASE='',
                               **{f'GIT_{who}_{what}': 'test@example.invalid' for who in ('AUTHOR', 'COMMITTER') for what in ('NAME', 'EMAIL')})

            def git(*args):
                return subprocess.run(['git', *args], cwd=root, env=environment, check=True, input='', capture_output=True, text=True).stdout.strip()

            def change(start, files):
                git('checkout', '-q', '--detach', start)
                for path, text in files.items():
                    (root / path).parent.mkdir(parents=True, exist_ok=True)
                    (root / path).write_text(text)
                git('add', '--all')
                git('commit', '-q', '-m', 'change')
                return git('rev-parse', 'HEAD')

            def merge(base, head):
                git('checkout', '-q', '--detach', base)
                git('merge', '-q', '--no-ff', '-m', 'merge', head)
                return git('rev-parse', 'HEAD')

            def abi(version):
                return f'#define KHAOZ_NATIVE_ABI_VERSION {version}u\n'

            def bump_check(commit):
                git('checkout', '-q', '--detach', commit)
                return subprocess.run(['bash', '-e', '-c', check], cwd=root, env=environment, capture_output=True, text=True)

            git('init', '-q')
            (root / '.git/info/exclude').write_text('__pycache__/\n')
            old_main = change(git('commit-tree', git('mktree'), '-m', 'empty'), {guard: (ROOT / guard).read_text(), number: abi(57), notes: 'old'})
            below = change(old_main, {number: abi(58), 'native/include/khaoz/below.h': '', notes: 'new'})
            main = merge(old_main, below)
            copy = git('commit-tree', f'{main}^{{tree}}', '-p', old_main, '-m', 'the same files on another branch')
            above = {'native/include/khaoz/above.h': ''}
            numbered, forgotten = change(below, {**above, number: abi(59)}), change(below, above)
            takes_back = change(numbered, {notes: 'old'})
            for case, head, base, reported, status, bumped in (
                    ('its run started before the landing below it', numbered, old_main, old_main, 0, True),
                    ('its base was the branch below it', numbered, below, below, 0, True),
                    ('GitHub reports the new main as its base', numbered, old_main, main, 0, True),
                    ('it forgot its own number', forgotten, old_main, old_main, 0, False),
                    ('it takes a file back to the old main', takes_back, old_main, old_main, 2, True),
                    ('it does that and GitHub reports the new main', takes_back, old_main, main, 2, True),
                    ('it does that and only its scope saw the old main', takes_back, main, old_main, 2, True),
                    ('its base has the files of main but never landed', numbered, copy, copy, 2, True)):
                with self.subTest(case=case):
                    landing = merge(main, head)
                    tested = merge(base, head) if base != copy else git(
                        'commit-tree', f'{landing}^{{tree}}', '-p', copy, '-p', head, '-m', 'merge')
                    result = self.group_lookup(
                        runs=[run(10, base=reported)], checkout=root, base=main, head=landing, merge=tested,
                        head_ref=f'refs/heads/gh-readonly-queue/main/pr-{PR}-{main}')
                    self.assertEqual(result.returncode, status, result.stdout + result.stderr)
                    self.assertEqual(bump_check(landing).returncode, 0 if bumped else 1)
            self.assertEqual(bump_check(merge(old_main, forgotten)).returncode, 0, 'the run of the pull request finds the missing number')

    def test_standalone_merge_group_scope_skips_selection_only_for_a_vouching_run(self):
        url = f'https://github.com/{REPO}/actions/runs/10/attempts/1'
        for workflow, _ in STANDALONE_VERDICTS:
            for case, options, reused in (('vouching run', {}, True),
                                          ('tree mismatch', dict(checkout_tree=OTHER_TREE), False),
                                          ('fork head', dict(pull_head=FORK), False)):
                with self.subTest(workflow=workflow, case=case):
                    outputs, summary = self.group_lookup(workflow=workflow, routes=(), step=True, **options)
                    if reused:
                        self.assertEqual(outputs, dict(reused='true', run=url, tree=TREE))
                        self.assertIn(f'Reused PR run {url}, attempt 1, tree {TREE}.', summary)
                    else:
                        self.assertEqual(outputs, {})
                        self.assertIn('runs in full', summary)

    def test_merge_group_standalone_verdict_refuses_a_carried_run(self):
        for workflow, name in STANDALONE_VERDICTS:
            for case, scope_job, status in (('scoped run', scope(10), 0),
                                            ('carried run', scope(10, action='skipped'), 2),
                                            ('held run', scope(10, conclusion='skipped'), 2)):
                with self.subTest(workflow=workflow, case=case):
                    result = self.group_lookup(workflow=workflow, routes=(),
                                               jobs={(10, 1): [scope_job, verdict(10, 'success', name=name)]})
                    self.assertEqual(result.returncode, status, result.stdout + result.stderr)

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
