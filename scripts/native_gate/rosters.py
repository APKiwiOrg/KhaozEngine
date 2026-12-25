"""The rosters of required tests, and the results of a run against them."""

import ast
from collections import namedtuple
import functools
import re
import runpy
import xml.etree.ElementTree as ET

from .steps import StepFailed
from .tree import digest

ROSTER = "native/scripts/check-required-tests.py"
NAMESPACE = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"

Result = namedtuple("Result", "name outcome seconds message")


def read_results(path):
    """The cases of a TRX file. A run that was cut short is no result."""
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
    def _module(self):
        return runpy.run_path(str(self.gate.root / ROSTER))

    def required(self, suite):
        return set(self._module["REQUIRED"][suite])

    @functools.lru_cache(maxsize=None)
    def digest(self, suite):
        """Hash the checker's code and the names it holds for one suite, so other suites can grow without a new run."""
        text = (self.gate.root / ROSTER).read_text(encoding="utf-8")
        code = [node for node in ast.parse(text).body
                if isinstance(node, (ast.FunctionDef, ast.ClassDef, ast.Import, ast.ImportFrom))]
        used = {name.id for node in code for name in ast.walk(node) if isinstance(name, ast.Name)}
        values = {name: _plain(self._module[name]) for name in sorted(used & self._module.keys())
                  if name != "REQUIRED" and not callable(self._module[name])}
        helpers = {path: self.gate.tree.files[path] for path in self.gate.references.closure(ROSTER)
                   if path.startswith("native/scripts/") and path != ROSTER and path.endswith(".py")}
        return digest([[ast.dump(node) for node in code], values, sorted(self.required(suite)), helpers])

    def check(self, suite, root):
        """Hold results against the suite's roster with the repository's own checker."""
        try:
            return self._module["check_results"](root, suite)
        except (KeyError, ValueError) as error:
            raise StepFailed(f"{suite}: {error}") from error

    def judge(self, suite, cases):
        """Check the cases of a suite that ran in several parts. Expected failures must be listed by name."""
        expected = sorted(name for name, passed in cases if not passed and self.gate.expects_failure(suite, name))
        root = ET.Element("TestRun")
        for name, passed in cases:
            outcome = "Passed" if passed or name in expected else "Failed"
            ET.SubElement(root, "UnitTestResult", testName=name, outcome=outcome)
        ET.SubElement(root, "Counters", total=str(len(cases)))
        self.check(suite, root)
        return expected


def _plain(value):
    if isinstance(value, (set, frozenset)):
        return sorted(map(repr, value))
    if isinstance(value, dict):
        return {repr(key): _plain(entry) for key, entry in value.items()}
    if isinstance(value, (list, tuple)):
        return [_plain(entry) for entry in value]
    return value if isinstance(value, (str, int, float, bool, type(None))) else re.sub(r" at 0x[0-9a-f]+", "", repr(value))
