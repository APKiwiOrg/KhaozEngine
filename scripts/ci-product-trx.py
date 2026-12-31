#!/usr/bin/env python3
"""Check that every expected test assembly produced one nonempty, passing TRX, and list them with their minutes."""
import argparse
from collections import Counter
from datetime import datetime
from pathlib import Path, PurePosixPath
import xml.etree.ElementTree as ET


def minutes(root):
    """How long the project ran, or None, because a report that cannot be read says nothing about a test."""
    times = root.find('{*}Times')
    try:
        start, finish = (datetime.fromisoformat(times.attrib[name]) for name in ('start', 'finish'))
        return (finish - start).total_seconds() / 60
    except (AttributeError, KeyError, TypeError, ValueError):
        return None


def validate(paths, expected, require_all):
    rows = []
    try:
        check(paths, expected, require_all, rows)
    finally:
        for elapsed, line in sorted(rows, key=lambda row: -1 if row[0] is None else row[0], reverse=True):
            print(f"{'?' if elapsed is None else format(elapsed, '.1f'):>6} min  {line}")


def refuse_late_rows(name, root):
    """A theory whose rows only the run knows is one listed test with many results, and the full GPU suites refuse it."""
    methods = {test.get('id'): test.find('{*}TestMethod') for test in root.iterfind('.//{*}UnitTest')}
    counts = Counter(result.get('testId') for result in root.iterfind('.//{*}UnitTestResult'))
    late = sorted(f"{methods[test].attrib['className']}.{methods[test].attrib['name']} has {count}"
                  for test, count in counts.items() if count > 1)
    if late:
        raise ValueError(f"{name}: a listed test has more than one result, so the nightly suites turn red. {', '.join(late)}. "
                         'Its rows must be known before the run. Leave DisableDiscoveryEnumeration out and give it '
                         'data that xUnit can serialize')


def check(paths, expected, require_all, rows):
    # The VSTest logger lowercases storage paths on every platform.
    expected_by_storage = {name.lower(): name for name in expected}
    if len(expected_by_storage) != len(expected):
        raise ValueError('Expected test assemblies must have distinct lowercase storage names')
    seen = set()
    for path in paths:
        root = ET.parse(path)
        assemblies = {PurePosixPath(test.attrib['storage'].replace('\\', '/')).stem.lower()
                      for test in root.findall('.//{*}UnitTest')}
        counters = root.findall('.//{*}Counters')
        if len(assemblies) != 1 or len(counters) != 1:
            raise ValueError(f'{path.name}: expected one test assembly and one set of TRX counters')
        storage_name, = assemblies
        assembly = expected_by_storage.get(storage_name)
        if assembly is None or assembly in seen:
            raise ValueError(f'{path.name}: unexpected or repeated test assembly {storage_name}')
        seen.add(assembly)
        values = counters[0].attrib
        total, executed, passed, failed = (int(values[key]) for key in ('total', 'executed', 'passed', 'failed'))
        rows.append((minutes(root), f'{assembly}: passed={passed}, executed={executed}, total={total}, failed={failed}'))
        if not 0 < passed == executed <= total or failed != 0 or (require_all and executed != total):
            raise ValueError(f'{path.name}: incomplete test execution')
        refuse_late_rows(assembly, root)
    if expected - seen:
        raise ValueError('Missing test results: ' + ', '.join(sorted(expected - seen)))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--require-all', action='store_true', help='Every fact must execute')
    parser.add_argument('results', type=Path)
    parser.add_argument('assemblies', nargs='+')
    args = parser.parse_args()
    paths = sorted(args.results.glob('*.trx')) if args.results.is_dir() else [args.results]
    try:
        validate(paths, set(args.assemblies), args.require_all)
    except (ET.ParseError, KeyError, OSError, ValueError) as error:
        parser.error(str(error))


if __name__ == '__main__':
    main()
