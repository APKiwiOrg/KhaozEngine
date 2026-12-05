#!/usr/bin/env python3
"""Require the latest completed Product CI verdict for this pull request head."""

import argparse
from datetime import datetime
import json
import os
import re
import subprocess
import sys
from time import monotonic

WORKFLOW = 'product-ci.yml'


class UnfinishedRun(Exception):
    def __init__(self, run_id):
        super().__init__(run_id)
        self.run_id = run_id


def read_rows(endpoint, key, deadline):
    timeout = min(40, deadline - monotonic())
    if timeout <= 0:
        raise TimeoutError('Prior verdict lookup exceeded its budget')
    response = subprocess.run(['gh', 'api', '--paginate', '--slurp', endpoint],
                              capture_output=True, text=True, timeout=timeout, check=True)
    pages = json.loads(response.stdout)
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


def matches_pr_head(run, number, head, current_run):
    if (run['id'] == current_run or run['head_sha'] != head or run['event'] != 'pull_request'
            or run['path'] != f'.github/workflows/{WORKFLOW}'):
        return False
    pull_requests = run['pull_requests']
    if not isinstance(pull_requests, list):
        raise ValueError('Invalid pull request associations')
    # GitHub omits the PR associations from a fork's workflow run.
    return not pull_requests or any(pr['number'] == number for pr in pull_requests)


def prior_verdict(repo, number, head, current_run):
    deadline = monotonic() + 90
    prefix = f'repos/{repo}/actions'
    query = f'event=pull_request&head_sha={head}&per_page=100'
    runs = read_rows(f'{prefix}/workflows/{WORKFLOW}/runs?{query}', 'workflow_runs', deadline)
    matching = [run for run in runs if matches_pr_head(run, number, head, current_run)]
    for run in matching:
        run_id = run['id']
        if type(run_id) is not int or run_id <= 0:
            raise ValueError('Invalid prior run ID')
        if run['status'] != 'completed':
            raise UnfinishedRun(run_id)
    if not matching:
        return None
    latest = max(matching, key=lambda run: (datetime.fromisoformat(run['created_at']), run['id']))
    run_id, attempt = latest['id'], latest['run_attempt']
    if type(attempt) is not int or attempt <= 0:
        raise ValueError('Invalid prior attempt ID')
    if latest['conclusion'] != 'success':
        return run_id, attempt, f"The prior Product CI run concluded {latest['conclusion']}."
    jobs = read_rows(f'{prefix}/runs/{run_id}/attempts/{attempt}/jobs?per_page=100', 'jobs', deadline)
    verdicts = [job for job in jobs if job['name'] == 'CI passed']
    if len(verdicts) == 1:
        job, = verdicts
        if (job['run_id'], job['run_attempt'], job['head_sha']) != (run_id, attempt, head):
            raise ValueError('CI passed job belongs to another run, attempt or head')
        if job['status'] == 'completed' and job['conclusion']:
            if job['conclusion'] == 'success':
                return run_id, attempt, None
            return run_id, attempt, f"The prior CI passed job concluded {job['conclusion']}."
    return run_id, attempt, 'The prior attempt has no unique completed CI passed verdict.'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('number', type=int)
    parser.add_argument('head')
    parser.add_argument('run', type=int)
    args = parser.parse_args()
    repo = os.environ.get('GITHUB_REPOSITORY', '')
    if (args.number <= 0 or args.run <= 0 or not re.fullmatch('[0-9a-f]{40}', args.head)
            or not re.fullmatch(r'[\w.-]+/[\w.-]+', repo, re.ASCII)):
        parser.error('Require a repository, pull request number, full head SHA and current run ID')
    try:
        verdict = prior_verdict(repo, args.number, args.head, args.run)
    except UnfinishedRun as error:
        url = f'https://github.com/{repo}/actions/runs/{error.run_id}'
        print(f'::error title=Prior verdict::Product CI run {error.run_id} is unfinished. {url}', file=sys.stderr)
        return 4
    except (LookupError, OSError, TypeError, ValueError, subprocess.SubprocessError):
        print('::error title=Prior verdict::Could not read a complete Product CI run and job history.', file=sys.stderr)
        return 3
    if verdict is None:
        print(f'::error title=Prior verdict::PR {args.number} at {args.head} has no finished CI passed verdict.',
              file=sys.stderr)
        return 1
    run_id, attempt, refusal = verdict
    url = f'https://github.com/{repo}/actions/runs/{run_id}/attempts/{attempt}'
    if refusal:
        print(f'::error title=Prior verdict::{refusal} {url}', file=sys.stderr)
        return 2
    print(f'Carried successful CI passed verdict from {url}.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
