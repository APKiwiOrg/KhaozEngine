#!/usr/bin/env python3
"""Propose the weights of the product tests from the result files of several Product CI runs.

Each RUN is a folder with the archives product-ci-linux-x64-N of its test parts, as `gh run download` leaves them."""
import argparse
from collections import Counter, defaultdict
from datetime import datetime
import json
import math
from pathlib import Path, PurePosixPath
import re
from statistics import median
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PROCESSORS = 4
WEIGHT_PER_SECOND = 2.5
DEFAULT_WEIGHT = 30
# Below this the start of the test host and the clock of the results decide the number.
SMALLEST_SECONDS = 30
PART = re.compile(r'product-ci-linux-x64-\d+')


def read_cases(path):
    """The project of a TRX file and when each of its cases ran."""
    project, cases = None, []
    for _, element in ET.iterparse(path):
        tag = element.tag.rsplit('}', 1)[-1]
        if tag == 'UnitTest':
            project = PurePosixPath(element.attrib['storage'].replace('\\', '/')).stem.lower()
        elif tag == 'UnitTestResult' and element.get('outcome') != 'NotExecuted' and element.get('duration'):
            hours, minutes, seconds = element.attrib['duration'].split(':')
            length = int(hours) * 3600 + int(minutes) * 60 + float(seconds)
            # .NET writes seven decimals and older versions of Python read six.
            end = datetime.fromisoformat(re.sub(r'(\.\d{6})\d+', r'\1', element.attrib['endTime'])).timestamp()
            cases.append((end - length, end))
    return project, cases


def processor_seconds(cases):
    """Share the processors evenly among the cases that run at each moment, so waiting for a neighbour costs nothing."""
    events = sorted((moment, step, project) for project, start, end in cases if end > start
                    for moment, step in ((start, 1), (end, -1)))
    seconds, running, last = Counter(), Counter(), None
    for moment, step, project in events:
        count = sum(running.values())
        if count:
            share = (moment - last) * min(1, PROCESSORS / count)
            for name, cases_of_it in running.items():
                seconds[name] += cases_of_it * share
        running[project] += step
        last = moment
    return seconds


def read_run(folder):
    """The processor seconds of each project, for every part of a run."""
    parts = {}
    for part in sorted(path for path in folder.iterdir() if path.is_dir() and PART.fullmatch(path.name)):
        cases = [(project, *case) for path in sorted(part.rglob('*.trx'))
                 for project, found in [read_cases(path)] for case in found]
        if cases:
            parts[f'{folder.name}/{part.name}'] = processor_seconds(cases)
    if not parts:
        raise ValueError(f'{folder}: no part with test results')
    return parts


def read_runs(folders, left_out=frozenset()):
    """The parts of several runs without the small projects and the ones to leave out."""
    parts = {part: {project: spent for project, spent in seconds.items() if spent >= SMALLEST_SECONDS and project not in left_out}
             for folder in folders for part, seconds in read_run(folder).items()}
    return {part: seconds for part, seconds in parts.items() if seconds}


def connected(parts):
    """The parts that shared projects connect, without a part that shares none, because it says nothing about the others."""
    found = []
    for part, projects in parts.items():
        joined = [group for group in found if any(projects.keys() & parts[other].keys() for other in group)]
        found = [group for group in found if group not in joined] + [[part, *(other for group in joined for other in group)]]
    found = [group for group in found if len(group) > 1]
    if len(found) != 1:
        raise ValueError('The cost of a test and the speed of a machine cannot be told apart, because these runs split the '
                         'projects in the same way. Add a run with another split')
    return {part: seconds for part, seconds in parts.items() if part in found[0]}


def solve(parts):
    """Split each measured time into the cost of the project and the slowness of the machine, 1 being the middle machine."""
    parts = connected(parts)
    costs = {project: 1.0 for seconds in parts.values() for project in seconds}
    slowness = {}

    def mean(values):
        return math.exp(sum(weight * math.log(value) for value, weight in values) / sum(weight for _, weight in values))

    for _ in range(5000):
        before = dict(costs)
        slowness = {part: mean([(spent / costs[project], spent) for project, spent in seconds.items()])
                    for part, seconds in parts.items()}
        middle = median(slowness.values())
        slowness = {part: value / middle for part, value in slowness.items()}
        costs = {project: mean([(seconds[project] / slowness[part], seconds[project])
                                for part, seconds in parts.items() if project in seconds]) for project in costs}
        if all(abs(costs[project] / before[project] - 1) < 1e-9 for project in costs):
            break
    return costs, slowness


def current_weights(manifest):
    return {Path(entry['roots'][0]).stem.lower(): entry.get('seconds', DEFAULT_WEIGHT)
            for entry in manifest.values() if entry['role'] == 'test'}


def report(parts, weights):
    costs, slowness = solve(parts)
    spread = defaultdict(list)
    for part, slow in slowness.items():
        for project, spent in parts[part].items():
            spread[project].append(spent / slow / costs[project])
    lines = ['Slowness of each machine, 1 is the middle']
    lines += [f'  {value:5.2f}  {part}' for part, value in sorted(slowness.items(), key=lambda item: item[1])]
    lines += ['Weight now, proposed, readings and their spread']
    lines += [f'  {weights.get(project, DEFAULT_WEIGHT):5}  {round(cost * WEIGHT_PER_SECOND, -1):5.0f}  {len(spread[project]):3}'
              f'  {min(spread[project]):.2f} to {max(spread[project]):.2f}  {project}'
              for project, cost in sorted(costs.items(), key=lambda item: -item[1])]
    lines += [f'Left out, it shares no project with another part: {part}' for part in parts if part not in slowness]
    return '\n'.join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('runs', nargs='+', type=Path, metavar='RUN')
    parser.add_argument('--before', nargs='+', type=Path, default=[], metavar='RUN', help='Runs from before the projects of --changed changed')
    parser.add_argument('--changed', nargs='+', default=[], metavar='PROJECT', help='Test projects to leave out of the runs of --before')
    args = parser.parse_args()
    try:
        parts = read_runs(args.runs) | read_runs(args.before, {project.lower() for project in args.changed})
        print(report(parts, current_weights(json.loads((ROOT / '.github/ci-projects.json').read_text()))))
    except (ET.ParseError, KeyError, OSError, ValueError) as error:
        parser.error(str(error))


if __name__ == '__main__':
    main()
