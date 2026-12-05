"""Verify the producer qualification and the image observed by the Jolt canary."""

import argparse
import json
import os
from pathlib import Path
import re
import sys

from gpu_suite_stage import check_loaded, check_qualification, host_library
from native_source import NATIVE, source_identity
from native_stage import LIBRARIES, sha256


def verify_producer(producer, expected_run=None):
    return (producer.get('repository') == 'APKiwiOrg/KhaozEngine' and producer.get('workflow') == 'product-ci.yml'
            and all(type(producer.get(key)) is int and producer[key] > 0
                    for key in ('run', 'attempt', 'job', 'artifact'))
            and re.fullmatch('[0-9a-f]{64}', producer.get('archive_sha256', '')) is not None
            and (expected_run is None or producer['run'] == expected_run))


def verify_load(receipt, observation, host, expected_run=None):
    if not verify_producer(receipt['producer'], expected_run):
        return ['NATIVE_PRODUCER_MISMATCH']
    staged = host_library(host, receipt['rid'])
    if problems := check_loaded(receipt, staged, observation):
        return problems
    return [] if sha256(staged) == receipt['sha256'] else ['NATIVE_DIGEST_MISMATCH']


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('receipt', type=Path)
    parser.add_argument('--library', type=Path)
    parser.add_argument('--rid', choices=LIBRARIES)
    parser.add_argument('--observation', type=Path)
    parser.add_argument('--test-host', type=Path)
    args = parser.parse_args()
    try:
        receipt = json.loads(args.receipt.read_text())
        current = None
        if os.environ.get('KE_PHYSICS_STAGE_SOURCE') == 'current':
            recovered = receipt.get('recovered_from') == 'current' and int(os.environ['GITHUB_RUN_ATTEMPT']) > 1
            if not recovered:
                current = int(os.environ['GITHUB_RUN_ID'])
        if args.library and args.rid:
            if not verify_producer(receipt['producer'], current):
                raise ValueError('NATIVE_PRODUCER_MISMATCH')
            check_qualification(receipt, source_identity(NATIVE), args.library / LIBRARIES[args.rid], args.rid)
        elif args.observation and args.test_host:
            observed = json.loads(args.observation.read_text())
            if problems := verify_load(receipt, observed, args.test_host, current):
                raise ValueError(', '.join(problems))
            print(json.dumps({'qualification': receipt, 'loaded': observed}, sort_keys=True))
        else:
            parser.error('Specify a staged library and RID or a canary observation and host directory')
    except (OSError, KeyError, TypeError, ValueError) as error:
        print(f'Native physics attestation refused: {error}', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
