"""Read a list of deliberate faults and record what became of each."""

from dataclasses import dataclass
import json
from pathlib import Path
import re
import tomllib

ROOT = Path(__file__).resolve().parents[1]
CONTROL = "control"
CPP_SUFFIXES = {".c", ".cpp", ".h", ".hpp", ".m", ".mm"}
NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
KEYS = {"name": str, "file": str, "old": str, "new": str, "tests": list, "project": str, "own-build": bool,
        "expect": str}
ENDINGS = ("failure", "crash", "hang")


class ControlFailure(Exception):
    """A test does not pass without a fault, so its failure would prove nothing."""


@dataclass(frozen=True)
class Fault:
    name: str
    file: str
    old: str
    new: str
    tests: tuple
    project: str
    own_build: bool
    expect: str

    @property
    def source(self):
        return (ROOT / self.file).resolve()

    @property
    def is_csharp(self):
        return self.source.suffix == ".cs"

    def text(self):
        return self.source.read_text(encoding="utf-8")

    def broken_text(self):
        return self.text().replace(self.old, self.new)


def problems_of(fault):
    if not NAME.fullmatch(fault.name) or fault.name == CONTROL:
        yield f"a name has letters, digits, dots, dashes and underscores, and is not {CONTROL}"
    if not fault.source.is_file() or not fault.source.is_relative_to(ROOT):
        yield f"{fault.file} is not a file of this tree"
        return
    if fault.source.suffix not in CPP_SUFFIXES and not fault.is_csharp:
        yield f"{fault.file} is neither C++ nor C#"
    count = fault.text().count(fault.old) if fault.old else 0
    if count != 1:
        yield f"the old text occurs {count} times in {fault.file}"
    if fault.old == fault.new:
        yield "the old and the new text are the same"
    if not fault.tests:
        yield "it names no test"
    if fault.is_csharp and not fault.project:
        yield "a C# fault names its test project"
    if fault.expect not in ENDINGS:
        yield f"expect is one of {', '.join(ENDINGS)}"


def read_faults(path):
    defaults = tomllib.loads(path.read_text(encoding="utf-8"))
    rows = defaults.pop("fault", [])
    faults, problems = [], []
    for number, row in enumerate(rows, 1):
        row = {"project": "", "own-build": False, "tests": [], "expect": "failure", **defaults, **row}
        name = str(row.get("name", f"fault {number}"))
        if row.keys() != KEYS.keys():
            problems.append(f"{name}: missing or unknown keys, {', '.join(sorted(row.keys() ^ KEYS.keys()))}")
            continue
        if wrong := [key for key, kind in KEYS.items() if not isinstance(row[key], kind)] or [
                "tests" for test in row["tests"] if not isinstance(test, str)]:
            problems.append(f"{name}: a value of the wrong type for {', '.join(wrong)}")
            continue
        fault = Fault(name, row["file"], row["old"], row["new"], tuple(row["tests"]), row["project"], row["own-build"],
                      row["expect"])
        problems.extend(f"{name}: {problem}" for problem in problems_of(fault))
        if name in {known.name for known in faults}:
            problems.append(f"{name}: used by more than one fault")
        faults.append(fault)
    if problems:
        raise ValueError("\n".join(problems))
    return faults


class Record:
    """The results of one run, written as they come, so that a stopped run still has them.

    An outcome is caught, survived, unclear or the reason why the fault was not run.
    """

    def __init__(self, path):
        self.path = path

    def add(self, name, outcome, detail):
        with self.path.open("a", encoding="utf-8") as file:
            file.write(json.dumps([name, outcome, detail]) + "\n")
        print(f"{outcome:12} {name}: {detail}", flush=True)

    def read(self):
        if not self.path.is_file():
            return {}
        rows = map(json.loads, self.path.read_text(encoding="utf-8").splitlines())
        return {name: (outcome, detail) for name, outcome, detail in rows}
