#!/usr/bin/env python3
"""Require the latest completed workflow verdict for this pull request head."""

import argparse
from datetime import datetime
import json
import os
import re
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
    return any(pr['number'] == number and (pr.get('base') or {}).get('sha') == base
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


def scoped_checkout(jobs, repo, prefix, run_id, attempt, head, deadline):
    scopes = [job for job in jobs if job['name'] == 'Scope']
    if len(scopes) != 1:
        return None
    job, = scopes
    if (job['run_id'], job['run_attempt'], job['head_sha'], job['status'], job['conclusion']) != (
            run_id, attempt, head, 'completed', 'success'):
        return None
    checkouts = [step for step in job['steps'] if re.fullmatch(r'Run actions/checkout@[0-9a-f]{40}', step['name'])]
    selections = [step for step in job['steps'] if step['name'] == 'Run ./.github/actions/native-ci-scope']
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


def prior_verdict(repo, number, head, current_run, workflow, base, checkout):
    deadline = monotonic() + 90
    prefix = f'repos/{repo}/actions'
    query = f'event=pull_request&head_sha={head}&per_page=100'
    listing = f'{prefix}/workflows/{workflow}/runs?{query}'
    verdict_name = VERDICT_NAMES[workflow]
    latest = latest_completed_run(listing, number, head, current_run, deadline, workflow, base)
    if latest is None:
        return None
    run_id, attempt = latest['id'], latest['run_attempt']
    if latest['conclusion'] != 'success':
        return run_id, attempt, f"The prior {workflow} run concluded {latest['conclusion']}."
    jobs = read_rows(f'{prefix}/runs/{run_id}/attempts/{attempt}/jobs?per_page=100', 'jobs', deadline)
    if workflow != PRODUCT and scoped_checkout(jobs, repo, prefix, run_id, attempt, head, deadline) != checkout:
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


def refusal(workflow, detail, status):
    prefix = '::error title=Prior verdict::' if workflow == PRODUCT else ''
    print(f'{prefix}{detail}', file=sys.stderr)
    return status


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('number', type=int)
    parser.add_argument('head')
    parser.add_argument('run', type=int)
    parser.add_argument('--workflow', choices=tuple(VERDICT_NAMES), default=PRODUCT)
    args = parser.parse_args()
    repo = os.environ.get('GITHUB_REPOSITORY', '')
    base = os.environ.get('PR_BASE', '')
    checkout = os.environ.get('GITHUB_SHA', '')
    if (args.number <= 0 or args.run <= 0 or not re.fullmatch('[0-9a-f]{40}', args.head)
            or not re.fullmatch(r'[\w.-]+/[\w.-]+', repo, re.ASCII)):
        parser.error('Require a repository, pull request number, full head SHA and current run ID')
    if args.workflow != PRODUCT and not all(re.fullmatch('[0-9a-f]{40}', sha) for sha in (base, checkout)):
        parser.error('Require a full PR base SHA and merge checkout SHA for a standalone verdict')
    try:
        verdict = prior_verdict(repo, args.number, args.head, args.run, args.workflow, base, checkout)
    except UnfinishedRun as error:
        url = f'https://github.com/{repo}/actions/runs/{error.run_id}'
        return refusal(args.workflow, f'Run {error.run_id} is unfinished. {url}', 4)
    except (AttributeError, LookupError, OSError, TypeError, ValueError, subprocess.SubprocessError):
        return refusal(args.workflow, 'Could not read a complete run and job history.', 3)
    if verdict is None:
        return refusal(args.workflow,
                       f'PR {args.number} at {args.head} has no finished {VERDICT_NAMES[args.workflow]} verdict.', 1)
    run_id, attempt, reason = verdict
    url = f'https://github.com/{repo}/actions/runs/{run_id}/attempts/{attempt}'
    if reason:
        return refusal(args.workflow, f'{reason} {url}', 2)
    print(f'Carried successful {VERDICT_NAMES[args.workflow]} verdict from {url}.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
