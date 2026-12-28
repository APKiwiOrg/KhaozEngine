import json
import re
import subprocess
import sys
from pathlib import Path


TARGETS = {
    'AgedMode2FullSceneMatchesFreshScene',
    'AlternatingKindsOnFocusedAndClipmapMatchIndependentControlInBothQueueOrders',
    'FullSceneMode2MatchesAffineControlAndLiteralWetDryCoverage',
}
TARGET_RESULT = re.compile(r'^\s*(Passed|Failed|Skipped)\s+KhaozEngine\.Tests\.Gpu\.'
                           r'WaterOpticsTriangleFullRenderGpuTests\.(\w+)\b')
FAILED_TEST = re.compile(r'^\s*Failed\s+\S+\s+\[')


def record(path, outcomes, stopped_after_target, test_exit=None):
    path.write_text(json.dumps({'Outcomes': outcomes, 'StoppedAfterWaterClass': stopped_after_target,
                                'TestExit': test_exit}, indent=2), encoding='utf-8')


def run(path, command):
    outcomes = {}
    seen_failure = False
    with subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                          errors='replace') as test:
        for line in test.stdout:
            print(line, end='', flush=True)
            seen_failure |= FAILED_TEST.match(line) is not None
            result = TARGET_RESULT.match(line)
            if result is None:
                continue
            outcome, method = result.groups()
            if method in TARGETS:
                outcomes[method] = outcome
            if not seen_failure and all(outcomes.get(target) == 'Passed' for target in TARGETS):
                if test.poll() is not None:
                    break
                record(path, outcomes, stopped_after_target=True)
                stopped = subprocess.run(['taskkill', '/PID', str(test.pid), '/T', '/F'],
                                         capture_output=True, text=True, timeout=30)
                if stopped.returncode and test.poll() is None:
                    raise RuntimeError(stopped.stderr or stopped.stdout)
                test.wait(timeout=30)
                print('All three water tests passed in the render-8 process. The rest of the shard was stopped.',
                      flush=True)
                return 0
        status = test.wait()
    record(path, outcomes, stopped_after_target=False, test_exit=status)
    return status or (0 if all(outcomes.get(target) == 'Passed' for target in TARGETS) else 1)


if __name__ == '__main__':
    raise SystemExit(run(Path(sys.argv[1]), sys.argv[2:]))
