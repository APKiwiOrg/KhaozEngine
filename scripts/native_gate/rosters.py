"""The results of a test run, and the lists of what must be, cannot be and may fail among them."""

from collections import namedtuple
import functools
import json
import runpy
import xml.etree.ElementTree as ET

from .steps import StepFailed
from .tree import GateError

ROSTER = "native/scripts/check-required-tests.py"
# What the Vulkan suites cannot do on a Mac, in groups with a reason each.
MOLTENVK = "scripts/native-gate-moltenvk.json"
NAMESPACE = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"

Result = namedtuple("Result", "name outcome seconds message owner")


def read_results(path):
    """The cases of a TRX file, and the file itself. A run that was cut short is no result."""
    try:
        root = ET.parse(path).getroot()
    except (OSError, ET.ParseError) as error:
        raise StepFailed(f"no readable test results: {error}") from error
    for info in root.iter(f"{NAMESPACE}RunInfo"):
        if info.get("outcome") == "Error" and "abort" in "".join(info.itertext()).lower():
            raise StepFailed("the test host stopped before the run was complete")
    owners = {}
    for unit in root.iter(f"{NAMESPACE}UnitTest"):
        method = unit.find(f"{NAMESPACE}TestMethod")
        if method is not None and (test_id := unit.get("id")) and (owner := method.get("className")):
            owners[test_id] = owner.partition(",")[0].strip()
    results = []
    for case in root.iter(f"{NAMESPACE}UnitTestResult"):
        hours, minutes, seconds = case.get("duration", "0:0:0").split(":")
        results.append(Result(case.get("testName"), case.get("outcome"), int(hours) * 3600 + int(minutes) * 60 + float(seconds),
                              case.findtext(f".//{NAMESPACE}Message") or "", owners.get(case.get("testId"))))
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

    @functools.cached_property
    def groups(self):
        """The groups of tests that a Vulkan suite leaves out or may fail on this host."""
        return json.loads((self.gate.root / MOLTENVK).read_text(encoding="utf-8")) if self.gate.is_mac else []

    def expected(self, suite, roster):
        """What to hold a suite against: its roster, the methods it leaves out and the text of each known failure."""
        groups = [group for group in self.groups if group["suite"] == suite]
        failures = {test: text for group in groups for test, text in group.get("failures", {}).items()}
        if not all(failures.values()):
            raise GateError(f"{MOLTENVK}: a known failure of {suite} has no text, so it would excuse every failure")
        expected = {"roster": roster, "absent": [test for group in groups for test in group.get("absent", ())], "failures": failures}
        return {label: value for label, value in expected.items() if value}

    def rows(self, roster, methods):
        """The required tests that are rows of these methods."""
        return sorted(row for row in self.required(roster) if row.partition("(")[0] in methods)

    def judge(self, expected, cases):
        """Hold a suite that ran in several parts against its lists."""
        root = ET.Element("TestRun")
        for name, outcome in cases:
            ET.SubElement(root, "UnitTestResult", testName=name, outcome=outcome)
        ET.SubElement(root, "Counters", total=str(len(cases)))
        return self.check(expected, root)

    def check(self, expected, root):
        """Hold all results of a suite against its lists. Returns the known failures that did not fail.

        For the roster's own checker a known failure counts as passed, since its step has compared the text, and so
        does each row that is left out.
        """
        cases = {case.get("testName"): case for case in root.findall(".//{*}UnitTestResult")}
        known, absent, roster = (expected.get(label, ()) for label in ("failures", "absent", "roster"))
        rows = self.rows(roster, absent) if absent else []
        if gone := {*known} - cases.keys() | {*absent} - {row.partition("(")[0] for row in rows}:
            raise StepFailed(f"{MOLTENVK} names tests that do not exist: {', '.join(sorted(gone))}")
        if idle := sorted(name for name in known if cases[name].get("outcome") not in ("Failed", "Passed")):
            raise StepFailed(f"{MOLTENVK} names tests that did not run: {', '.join(idle)}")
        failed = [name for name in known if cases[name].get("outcome") == "Failed"]
        for name in failed:
            cases[name].set("outcome", "Passed")
        for row in rows:
            ET.SubElement(root, "UnitTestResult", testName=row, outcome="Passed")
        counters = root.find(".//{*}Counters")
        counters.set("total", str(int(counters.get("total")) + len(rows)))
        try:
            if roster:
                self._checker["check_results"](root, roster)
        except (KeyError, ValueError) as error:
            raise StepFailed(f"{roster}: {error}") from error
        return sorted({*known}.difference(failed))
