"""Run the tests of one file at the same time."""

from concurrent.futures import ThreadPoolExecutor
import unittest


class SideBySide(unittest.TestSuite):
    """For tests that keep to a folder of their own and only wait for the processes they start, so threads are enough."""

    def run(self, result, debug=False):
        def alone(test):
            own = unittest.TestResult()
            test.run(own)
            return own

        with ThreadPoolExecutor(6) as pool:
            for own in pool.map(alone, self):
                result.testsRun += own.testsRun
                for kind in ("failures", "errors", "skipped", "expectedFailures", "unexpectedSuccesses"):
                    getattr(result, kind).extend(getattr(own, kind))
        return result
