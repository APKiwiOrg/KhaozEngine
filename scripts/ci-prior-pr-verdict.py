#!/usr/bin/env python3
"""Require the latest completed workflow verdict for this pull request head, or for a merge group's tree."""

import argparse
from datetime import datetime
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
from time import monotonic

from github_checkout_log import checkout_log_sha, job_log_rows

PRODUCT = 'product-ci.yml'
VERDICT_NAMES = {
    PRODUCT: 'CI passed',
    'foliage-conformance.yml': 'Foliage conformance passed',
    'windows-console.yml': 'Windows console regression passed',
}
SELECTION_STEPS = {PRODUCT: 'Resolve build and test roots'}
NATIVE_SCOPE_STEP = 'Run ./.github/actions/native-ci-scope'
# A label removal reruns only the lanes it releases, so its verdict carries the rest from another tree.
GROUP_REQUIRED_JOBS = {PRODUCT: ('Linux x64 product',)}
# A run without a native Linux build, or with one test part, skips this job and compiles in the parts.
PRODUCT_OUTPUT_JOB = 'Build: product test output'
METAL_OUTPUT_JOB = 'Build: Metal test output'
PRODUCT_TEST_PART = re.compile(r'Test: product (?:Windows )?\(\d+\)')
ROUTE_WRAPPERS = {'gpu': ('GPU', 'GPU Metal'), 'terrain': ('Terrain format',),
                  'tooling': ('Tooling validation',), 'nav': ('Tooling validation',)}
QUEUE_REF = re.compile(r'refs/heads/gh-readonly-queue/main/pr-([1-9][0-9]*)-([0-9a-f]{40})')
SHA = re.compile('[0-9a-f]{40}')
# A full group scope from these content rules matches its PR run. Any other full scope is ci-scope's fallback.
CONTENT_FULL = re.compile(r'Full run: .+ (?:changes shared files|matches no rule|changes the rules|changes the workflow)')


class UnfinishedRun(Exception):
    def __init__(self, run_id):
        super().__init__(run_id)
        self.run_id = run_id


def read_api(endpoint, deadline, *options):
    timeout = min(40, deadline - monotonic())
    if timeout <= 0:
        raise TimeoutError('Prior verdict lookup exceeded its budget')
    response = subprocess.run(['gh', 'api', *options, endpoint],
                              capture_output=True, text=True, timeout=timeout, check=True)
    return response.stdout


def read_rows(endpoint, key, deadline):
    pages = json.loads(read_api(endpoint, deadline, '--paginate', '--slurp'))
    if not isinstance(pages, list) or not pages:
        raise ValueError(f'Missing {key} pages')
    rows = []
    total = pages[0]['total_count']
    if type(total) is not int or total < 0:
        raise ValueError(f'Invalid {key} count')
    for page in pages:
        if page['total_count'] != total or not isinstance(page[key], list):
            raise ValueError(f'Inconsistent {key} pages')
        rows.extend(page[key])
    if len(rows) != total or len({row['id'] for row in rows}) != total:
        raise ValueError(f'Incomplete {key} listing')
    return rows


def matches_pr_head(run, number, head, current_run, workflow, base):
    if (run['id'] == current_run or run['head_sha'] != head or run['event'] != 'pull_request'
            or run['path'] != f'.github/workflows/{workflow}'):
        return False
    pull_requests = run['pull_requests']
    if not isinstance(pull_requests, list) or not all(
            isinstance(pr, dict) and type(pr.get('number')) is int and pr['number'] > 0 for pr in pull_requests):
        raise ValueError('Invalid pull request associations')
    if workflow == PRODUCT:
        # GitHub can omit PR associations for forks.
        return not pull_requests or any(pr['number'] == number for pr in pull_requests)
    return any(pr['number'] == number and (base is None or (pr.get('base') or {}).get('sha') == base)
               and (pr.get('head') or {}).get('sha') == head for pr in pull_requests)


def latest_completed_run(listing, number, head, current_run, deadline, workflow, base):
    runs = read_rows(listing, 'workflow_runs', deadline)
    matching = [run for run in runs if matches_pr_head(run, number, head, current_run, workflow, base)]
    for run in matching:
        run_id = run['id']
        if type(run_id) is not int or run_id <= 0:
            raise ValueError('Invalid prior run ID')
        if run['status'] != 'completed':
            raise UnfinishedRun(run_id)
    latest = max(matching, key=lambda run: (datetime.fromisoformat(run['created_at']), run['id']), default=None)
    if latest is not None and (type(latest['run_attempt']) is not int or latest['run_attempt'] <= 0):
        raise ValueError('Invalid prior attempt ID')
    return latest


def scoped_checkout(jobs, repo, prefix, run_id, attempt, head, deadline, workflow):
    scopes = [job for job in jobs if job['name'] == 'Scope']
    if len(scopes) != 1:
        return None
    job, = scopes
    if (job['run_id'], job['run_attempt'], job['head_sha'], job['status'], job['conclusion']) != (
            run_id, attempt, head, 'completed', 'success'):
        return None
    selection_step = SELECTION_STEPS.get(workflow, NATIVE_SCOPE_STEP)
    checkouts = [step for step in job['steps'] if re.fullmatch(r'Run actions/checkout@[0-9a-f]{40}', step['name'])]
    selections = [step for step in job['steps'] if step['name'] == selection_step]
    if len(checkouts) != 1 or len(selections) != 1:
        return None
    checkout, = checkouts
    selection, = selections
    if (checkout['number'] >= selection['number'] or any(
            step['status'] != 'completed' or step['conclusion'] != 'success' for step in (checkout, selection))):
        return None
    job_id = job['id']
    if type(job_id) is not int or job_id <= 0:
        return None
    log = read_api(f'{prefix}/jobs/{job_id}/logs', deadline, '--allow-escape-sequences')
    return checkout_log_sha(job_log_rows(log), checkout['name'], repo)


def tree_and_parents(repo, commit, deadline):
    local = subprocess.run(['git', 'show', '--no-patch', '--format=%T %P', commit],
                           capture_output=True, text=True, env={**os.environ, 'GIT_NO_LAZY_FETCH': '1'})
    if local.returncode == 0:
        names = local.stdout.split()
    else:
        entry = json.loads(read_api(f'repos/{repo}/git/commits/{commit}', deadline))
        if entry['sha'] != commit:
            raise ValueError('GitHub returned a different commit')
        names = [entry['tree']['sha'], *(parent['sha'] for parent in entry['parents'])]
    if not names or not all(map(SHA.fullmatch, names)):
        raise ValueError('Invalid commit')
    return names[0], names[1:]


def same_repository(owner, repo):
    head = owner.get('head_repository') or owner.get('head', {}).get('repo') or {}
    base = owner.get('repository') or owner.get('base', {}).get('repo') or {}
    return (base.get('full_name') == repo and head.get('full_name') == repo
            and type(base.get('id')) is int and head.get('id') == base.get('id'))


def git(*args):
    return subprocess.run(['git', *args], capture_output=True, check=True, env={**os.environ, 'GIT_NO_LAZY_FETCH': '1'}).stdout


def base_problem(base, group):
    """Say why a run whose pull request had this base selected less than the merge group does."""
    if base == group['base']:
        return None
    if not SHA.fullmatch(base):
        raise ValueError('Invalid pull request base')
    if git('merge-base', '--all', base, group['base']).decode().split() != [base]:
        return f"The prior run's pull request base {base} is no ancestor of the merge group base {group['base']}."
    selected, landing = (set(git('diff', '--name-only', '--no-renames', '-z', commit, group['tree']).split(b'\0'))
                         for commit in (base, group['base']))
    if missed := sorted(landing - selected):
        return (f"The prior run's pull request did not change {len(missed)} files that the merge group changes, "
                f'such as {os.fsdecode(missed[0])}.')
    return None


def group_run_problem(run, repo, number, head, group):
    if not same_repository(run, repo):
        return 'The prior run did not come from this repository.'
    bases = [(pr.get('base') or {}).get('sha') for pr in run['pull_requests']
             if pr['number'] == number and (pr.get('head') or {}).get('sha') == head]
    if len(bases) != 1:
        return f'The prior run names no single base of pull request {number}.'
    return base_problem(bases[0], group)


# A job that picks the others, builds for them or sums them up passes without a test.
NO_TEST = re.compile(r' / (?:select(?: legs)?|Build: .*|[a-z-]+-result)$')


def route_problem(jobs, run_id, route, wrapper):
    calls = [job for job in jobs if job['name'] == wrapper or job['name'].startswith(f'{wrapper} / ')]
    if any(job['run_id'] != run_id for job in calls):
        raise ValueError('Route job belongs to another run')
    if not calls or any(job['name'] == wrapper for job in calls):
        return f'The prior attempt skipped the {route} route this merge group selects.'
    if (not any(job['conclusion'] == 'success' and not NO_TEST.search(job['name']) for job in calls)
            or any((job['status'], job['conclusion']) not in (('completed', 'success'), ('completed', 'skipped'))
                   for job in calls)):
        return f'The prior attempt did not pass the {route} route.'
    return None


def group_problem(jobs, repo, prefix, run_id, attempt, head, deadline, workflow, group):
    checkout = scoped_checkout(jobs, repo, prefix, run_id, attempt, head, deadline, workflow)
    if checkout is None:
        return 'The prior attempt has no successful scoped checkout.'
    tree, parents = tree_and_parents(repo, checkout, deadline)
    if tree != group['tree']:
        return f"The prior attempt tested tree {tree}, not the merge group tree {group['tree']}."
    if len(parents) != 2:
        return 'The prior attempt did not test a merge of the pull request into its base.'
    # GitHub reports the base that a pull request has today, and the tested merge keeps the one it had.
    if problem := base_problem(parents[0], group):
        return problem
    product_tests = tuple(f'Test: product ({part})' for part in group['product_test_parts'])
    windows_parts = group['windows_test_parts']
    windows_tests = ('Build: Windows product test output',
                     *(f'Test: product Windows ({part})' for part in windows_parts)) if windows_parts else ()
    for name in (*GROUP_REQUIRED_JOBS.get(workflow, ()), *product_tests, *windows_tests):
        matching = [job for job in jobs if job['name'] == name]
        if (len(matching) != 1 or (matching[0]['run_id'], matching[0]['run_attempt']) != (run_id, attempt)
                or (matching[0]['status'], matching[0]['conclusion']) != ('completed', 'success')):
            return f'The prior attempt did not run {name}.'
    if workflow == PRODUCT:
        # A smaller selection numbers its parts anew, so every part of the prior run has to be green.
        for job in jobs:
            if PRODUCT_TEST_PART.fullmatch(job['name']) and (job['status'], job['conclusion']) != ('completed', 'success'):
                return f"The prior attempt did not pass {job['name']}."
        outputs = [(job['run_id'], job['status'], job['conclusion']) for job in jobs if job['name'] == PRODUCT_OUTPUT_JOB]
        if len(outputs) != 1 or outputs[0] not in ((run_id, 'completed', 'success'), (run_id, 'completed', 'skipped')):
            return f'The prior attempt did not pass or skip {PRODUCT_OUTPUT_JOB}.'
        metal = [job for job in jobs if job['name'] == METAL_OUTPUT_JOB]
        if len(metal) > 1 or any((job['run_id'], job['run_attempt'], job['status']) != (run_id, attempt, 'completed')
                                 or job['conclusion'] not in ('success', 'skipped') for job in metal):
            return f'The prior attempt did not pass or skip {METAL_OUTPUT_JOB}.'
    for route in group['routes']:
        wrappers = ROUTE_WRAPPERS[route]
        if route == 'terrain' and 'gpu' not in group['routes']:
            wrappers += ('Terrain format macOS',)
        if route == 'tooling' and 'renderer' in group['tooling_suites']:
            wrappers += ('Tooling validation macOS',)
        for wrapper in wrappers:
            if problem := route_problem(jobs, run_id, route, wrapper):
                return problem
    return None


def prior_verdict(repo, number, head, current_run, workflow, base, checkout, group=None):
    deadline = monotonic() + 90
    prefix = f'repos/{repo}/actions'
    query = f'event=pull_request&head_sha={head}&per_page=100'
    listing = f'{prefix}/workflows/{workflow}/runs?{query}'
    verdict_name = VERDICT_NAMES[workflow]
    # A merge group binds the run to its base after selecting the newest run for the head.
    base = None if group else base
    latest = latest_completed_run(listing, number, head, current_run, deadline, workflow, base)
    if latest is None:
        return None
    run_id, attempt = latest['id'], latest['run_attempt']
    if latest['conclusion'] != 'success':
        return run_id, attempt, f"The prior {workflow} run concluded {latest['conclusion']}."
    if group and (problem := group_run_problem(latest, repo, number, head, group)):
        return run_id, attempt, problem
    jobs = read_rows(f'{prefix}/runs/{run_id}/attempts/{attempt}/jobs?per_page=100', 'jobs', deadline)
    if group:
        if problem := group_problem(jobs, repo, prefix, run_id, attempt, head, deadline, workflow, group):
            return run_id, attempt, problem
    elif workflow != PRODUCT and scoped_checkout(jobs, repo, prefix, run_id, attempt, head, deadline,
                                                 workflow) != checkout:
        return run_id, attempt, 'The prior attempt has no successful Scope for this merge checkout.'
    refreshed = latest_completed_run(listing, number, head, current_run, deadline, workflow, base)
    if refreshed is None:
        return run_id, attempt, 'The selected run disappeared from the matching run history.'
    if refreshed['id'] != run_id:
        return run_id, attempt, f"Run {refreshed['id']} is now the newest matching run."
    if (refreshed['run_attempt'], refreshed['conclusion']) != (attempt, latest['conclusion']):
        return run_id, attempt, 'The selected run changed attempt or conclusion during the verdict lookup.'
    verdicts = [job for job in jobs if job['name'] == verdict_name]
    if len(verdicts) == 1:
        job, = verdicts
        if (job['run_id'], job['run_attempt'], job['head_sha']) != (run_id, attempt, head):
            raise ValueError('Verdict job belongs to another run, attempt or head')
        if job['status'] == 'completed' and job['conclusion']:
            if job['conclusion'] == 'success':
                return run_id, attempt, None
            return run_id, attempt, f"The prior {verdict_name} job concluded {job['conclusion']}."
    return run_id, attempt, f'The prior attempt has no unique completed {verdict_name} verdict.'


def merge_group_request(repo, event_path, routes):
    """Return the PR number, PR head and group binding named by a merge group event."""
    deadline = monotonic() + 30
    group = json.loads(Path(event_path).read_text())['merge_group']
    queued = QUEUE_REF.fullmatch(group['head_ref'])
    if not queued or queued[2] != group['base_sha'] or not SHA.fullmatch(group['head_sha']):
        raise ValueError('The merge group does not name one queued pull request on main')
    number = int(queued[1])
    pull = json.loads(read_api(f'repos/{repo}/pulls/{number}', deadline))
    head = pull['head']['sha']
    if pull['number'] != number or not SHA.fullmatch(head):
        raise ValueError('GitHub returned a different pull request')
    binding = dict(base=group['base_sha'], tree=tree_and_parents(repo, group['head_sha'], deadline)[0], routes=routes)
    return number, head, binding, same_repository(pull, repo)


def refusal(workflow, detail, status, group=False):
    prefix = '::error title=Prior verdict::' if workflow == PRODUCT and not group else ''
    print(f'{prefix}{detail}', file=sys.stderr)
    return status


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('number', type=int, nargs='?')
    parser.add_argument('head', nargs='?')
    parser.add_argument('run', type=int)
    parser.add_argument('--workflow', choices=tuple(VERDICT_NAMES), default=PRODUCT)
    parser.add_argument('--merge-group', type=Path, metavar='EVENT',
                        help='Find the pull request run that already passed this merge group event tree')
    parser.add_argument('--routes', default='[]', help='JSON array of the routes the merge group selects')
    parser.add_argument('--tooling-suites', type=json.loads, help='JSON array of the tooling suites the merge group selects')
    parser.add_argument('--product-test-parts', type=json.loads, help='JSON array of product test parts the group selects')
    parser.add_argument('--windows-test-parts', type=json.loads, help='JSON array of Windows test parts the group selects')
    parser.add_argument('--scope-full', choices=('true', 'false'), help="Whether the merge group's scope is full")
    parser.add_argument('--scope-reason', default='', help="The merge group scope's reason")
    args = parser.parse_args()
    repo = os.environ.get('GITHUB_REPOSITORY', '')
    base = os.environ.get('PR_BASE', '')
    checkout = os.environ.get('GITHUB_SHA', '')
    group = args.merge_group is not None
    routes = json.loads(args.routes)
    suites = args.tooling_suites
    parts = args.product_test_parts
    windows = args.windows_test_parts
    if (args.run <= 0 or not re.fullmatch(r'[\w.-]+/[\w.-]+', repo, re.ASCII)
            or not isinstance(routes, list) or not set(routes) <= ROUTE_WRAPPERS.keys()
            or not isinstance(suites or [], list) or ('tooling' in routes) and not suites
            or (args.number is None) != group or (routes and not group) or (args.scope_full is None) == group
            or (not group and (args.number <= 0 or not SHA.fullmatch(args.head or '')))):
        parser.error('Require a repository, current run ID, and a pull request number and full head SHA '
                     'or a merge group event with known routes and scope')
    if group and args.workflow == PRODUCT:
        planner = runpy.run_path(str(Path(__file__).with_name('ci-product-build.py')))
        for platform, numbers, expected in (('Linux', parts, planner['full_test_parts']()),
                                             ('Windows', windows, planner['full_windows_test_parts']())):
            if (not isinstance(numbers, list) or any(type(part) is not int for part in numbers)
                    or numbers != expected[:len(numbers)] or (args.scope_full == 'true' and numbers != expected)):
                parser.error(f'Require the complete sequence of selected {platform} product test parts')
    elif parts is not None or windows is not None:
        parser.error('Product test parts apply only to Product CI merge groups')
    if not group and args.workflow != PRODUCT and not all(SHA.fullmatch(sha) for sha in (base, checkout)):
        parser.error('Require a full PR base SHA and merge checkout SHA for a standalone verdict')
    binding = None
    number, head = args.number, args.head
    if group and args.scope_full == 'true' and not CONTENT_FULL.fullmatch(args.scope_reason):
        return refusal(args.workflow, f'The merge group scope fell back to a full run ({args.scope_reason}), '
                                      'so no PR run can vouch for it.', 2, group)
    try:
        if group:
            number, head, binding, same = merge_group_request(repo, args.merge_group, routes)
            binding.update(product_test_parts=parts or [], windows_test_parts=windows or [], tooling_suites=suites or [])
            if not same:
                return refusal(args.workflow, f'PR {number} comes from a fork, so its runs cannot vouch.', 2, group)
        verdict = prior_verdict(repo, number, head, args.run, args.workflow, base, checkout, binding)
    except UnfinishedRun as error:
        url = f'https://github.com/{repo}/actions/runs/{error.run_id}'
        return refusal(args.workflow, f'Run {error.run_id} is unfinished. {url}', 4, group)
    except (AttributeError, LookupError, OSError, TypeError, ValueError, subprocess.SubprocessError):
        return refusal(args.workflow, 'Could not read a complete run and job history.', 3, group)
    if verdict is None:
        return refusal(args.workflow,
                       f'PR {number} at {head} has no finished {VERDICT_NAMES[args.workflow]} verdict.', 1, group)
    run_id, attempt, reason = verdict
    url = f'https://github.com/{repo}/actions/runs/{run_id}/attempts/{attempt}'
    if reason:
        return refusal(args.workflow, f'{reason} {url}', 2, group)
    if group:
        print(json.dumps(dict(run=run_id, attempt=attempt, url=url, tree=binding['tree'], routes=sorted(routes))))
        return 0
    print(f'Carried successful {VERDICT_NAMES[args.workflow]} verdict from {url}.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
