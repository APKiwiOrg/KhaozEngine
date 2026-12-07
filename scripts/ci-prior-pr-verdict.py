#!/usr/bin/env python3
"""Require tested Product CI and any newer released validation for this pull request head."""

import argparse
from datetime import datetime
import json
import os
import re
import subprocess
import sys
from time import monotonic

WORKFLOW = 'product-ci.yml'
RUN_TITLE = re.compile(r'Product CI pull request ([1-9][0-9]*) / (test|release-product|release-gpu|carry)')
RELEASE_JOB = 'Test: released validation lanes'
PREREQUISITES = 'Check release prerequisites'
LANES = {'GPU', 'Terrain format', 'Tooling validation'}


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


def matches_pr_head(run, number, head):
    if (run['head_sha'] != head or run['event'] != 'pull_request'
            or run['path'] != f'.github/workflows/{WORKFLOW}'):
        return False
    pull_requests = run['pull_requests']
    if not isinstance(pull_requests, list) or not all(
            isinstance(pr, dict) and type(pr.get('number')) is int and pr['number'] > 0 for pr in pull_requests):
        raise ValueError('Invalid pull request associations')
    # GitHub omits the PR associations from a fork's workflow run.
    return not pull_requests or any(pr['number'] == number for pr in pull_requests)


def run_order(run):
    return datetime.fromisoformat(run['created_at']), run['id']


def evidence_runs(listing, number, head, current_run, deadline):
    tested, releases, unclassified = [], [], []
    for run in read_rows(listing, 'workflow_runs', deadline):
        if not matches_pr_head(run, number, head):
            continue
        if any(type(run[key]) is not int or run[key] <= 0 for key in ('id', 'run_attempt')):
            raise ValueError('Invalid prior run or attempt ID')
        title = RUN_TITLE.fullmatch(run['display_title'])
        if title is None:
            if run['status'] != 'completed':
                raise UnfinishedRun(run['id'])
            unclassified.append(run)
            continue
        if int(title[1]) != number and not run['pull_requests']:
            continue
        if int(title[1]) != number:
            raise ValueError('Wrong Product CI pull request')
        kind = title[2]
        if kind == 'carry':
            continue
        if kind == 'test':
            if run['id'] == current_run:
                continue
            if run['status'] != 'completed':
                raise UnfinishedRun(run['id'])
            tested.append(run)
        else:
            releases.append((kind, run))
    latest = max(tested, key=run_order, default=None)
    if latest is None:
        return None, []
    if any(run_order(run) > run_order(latest) for run in unclassified):
        raise ValueError('Missing Product CI run type')
    return latest, sorted(((kind, run) for kind, run in releases if run_order(run) > run_order(latest)),
                          key=lambda release: run_order(release[1]), reverse=True)


def release_results(prefix, run, head, deadline):
    run_id, attempt = run['id'], run['run_attempt']
    jobs = read_rows(f'{prefix}/runs/{run_id}/jobs?filter=all&per_page=100', 'jobs', deadline)
    markers = {}
    for job in jobs:
        if job['name'] != RELEASE_JOB:
            continue
        number = job['run_attempt']
        if ((job['run_id'], job['head_sha']) != (run_id, head)
                or type(number) is not int or not 0 < number <= attempt or number in markers):
            raise ValueError('Invalid released validation job identity')
        markers[number] = job
    marker_attempt = max(markers, default=0)
    # A failed-jobs retry can reuse a successful job once its dependent publisher has started.
    reused = marker_attempt and any(job['name'] == 'CI passed' and job['run_attempt'] == attempt
                                   and job.get('started_at') and job['status'] in ('in_progress', 'completed')
                                   for job in jobs)
    marker = markers.get(marker_attempt)
    if marker is None or (marker_attempt != attempt and not reused) or marker['status'] != 'completed':
        if run['status'] != 'completed':
            raise UnfinishedRun(run_id)
        return {PREREQUISITES: 'missing'}
    results = {}
    for step in marker['steps']:
        name = step['name']
        if name in LANES or name == PREREQUISITES:
            if name in results or step['status'] != 'completed' or not step['conclusion']:
                raise ValueError('Invalid released validation step')
            results[name] = step['conclusion']
    if results.keys() != LANES | {PREREQUISITES}:
        return {PREREQUISITES: 'incomplete'}
    if marker['conclusion'] != 'success' and set(results.values()) <= {'success', 'skipped'}:
        return {PREREQUISITES: marker['conclusion'] or 'incomplete'}
    return results


def released_lane_refusal(prefix, releases, head, deadline):
    remaining = LANES.copy()
    for kind, run in releases:
        possible = LANES if kind == 'release-product' else {'GPU'}
        relevant = remaining & possible
        if not relevant:
            continue
        results = release_results(prefix, run, head, deadline)
        if results[PREREQUISITES] != 'success':
            return run['id'], run['run_attempt'], f"Released validation prerequisites concluded {results[PREREQUISITES]}."
        for lane in sorted(relevant):
            result = results[lane]
            if result == 'skipped':
                continue
            if result != 'success':
                return run['id'], run['run_attempt'], f'{lane} released validation concluded {result}.'
            remaining.remove(lane)
    return None


def prior_verdict(repo, number, head, current_run):
    deadline = monotonic() + 90
    prefix = f'repos/{repo}/actions'
    query = f'event=pull_request&head_sha={head}&per_page=100'
    listing = f'{prefix}/workflows/{WORKFLOW}/runs?{query}'
    latest, releases = evidence_runs(listing, number, head, current_run, deadline)
    if latest is None:
        return None
    run_id, attempt = latest['id'], latest['run_attempt']
    if latest['conclusion'] != 'success':
        return run_id, attempt, f"The prior Product CI run concluded {latest['conclusion']}."
    jobs = read_rows(f'{prefix}/runs/{run_id}/attempts/{attempt}/jobs?per_page=100', 'jobs', deadline)
    if refusal := released_lane_refusal(prefix, releases, head, deadline):
        return refusal
    refreshed, refreshed_releases = evidence_runs(listing, number, head, current_run, deadline)
    if refreshed is None:
        return run_id, attempt, 'The selected Product CI run disappeared from the matching run history.'
    if refreshed['id'] != run_id:
        return run_id, attempt, f"Run {refreshed['id']} is now the newest matching Product CI run."
    if (refreshed['run_attempt'], refreshed['conclusion']) != (attempt, latest['conclusion']):
        return run_id, attempt, 'The selected Product CI run changed attempt or conclusion during the verdict lookup.'
    release_attempts = [(kind, run['id'], run['run_attempt']) for kind, run in releases]
    if release_attempts != [(kind, run['id'], run['run_attempt']) for kind, run in refreshed_releases]:
        return run_id, attempt, 'Released validation runs changed during the verdict lookup.'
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
