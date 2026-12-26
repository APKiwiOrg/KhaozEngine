"""The results of a test run, and the rosters of tests that must be among them."""

from collections import namedtuple
import functools
import runpy
import xml.etree.ElementTree as ET

from .steps import StepFailed

ROSTER = "native/scripts/check-required-tests.py"
NAMESPACE = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"

Result = namedtuple("Result", "name outcome seconds message")


def read_results(path):
    """The cases of a TRX file, and the file itself. A run that was cut short is no result."""
    try:
        root = ET.parse(path).getroot()
    except (OSError, ET.ParseError) as error:
        raise StepFailed(f"no readable test results: {error}") from error
    for info in root.iter(f"{NAMESPACE}RunInfo"):
        if info.get("outcome") == "Error" and "abort" in "".join(info.itertext()).lower():
            raise StepFailed("the test host stopped before the run was complete")
    results = []
    for case in root.iter(f"{NAMESPACE}UnitTestResult"):
        hours, minutes, seconds = case.get("duration", "0:0:0").split(":")
        results.append(Result(case.get("testName"), case.get("outcome"), int(hours) * 3600 + int(minutes) * 60 + float(seconds),
                              case.findtext(f".//{NAMESPACE}Message") or ""))
    counters = root.find(f".//{NAMESPACE}Counters")
    if counters is None or int(counters.get("total")) != len(results):
        raise StepFailed("the totals of the test results do not match their cases")
    return root, results


def class_of(name):
    return name.partition("(")[0].rpartition(".")[0]


class Rosters:
    def __init__(self, gate):
        self.gate = gate

    @functools.cached_property
    def _checker(self):
        return runpy.run_path(str(self.gate.root / ROSTER))

    def required(self, suite):
        return set(self._checker["REQUIRED"][suite])

    def judge(self, suite, cases):
        """Hold a suite that ran in several parts against its roster."""
        root = ET.Element("TestRun")
        for name, outcome in cases:
            ET.SubElement(root, "UnitTestResult", testName=name, outcome=outcome)
        ET.SubElement(root, "Counters", total=str(len(cases)))
        self.check(suite, root)

    def check(self, suite, root):
        """Hold results against the suite's roster with the repository's own checker. An expected failure counts as run."""
        for case in root.findall(".//{*}UnitTestResult"):
            if case.get("outcome") == "Failed" and self.gate.expects_failure(suite, case.get("testName")):
                case.set("outcome", "Passed")
        try:
            self._checker["check_results"](root, suite)
        except (KeyError, ValueError) as error:
            raise StepFailed(f"{suite}: {error}") from error
