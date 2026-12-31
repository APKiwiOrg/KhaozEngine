"""The Python tests that the native lint job of Product CI starts, chosen by the files they read."""

import functools
import posixpath
import re

from .lint_steps import TIDY
from .steps import Step, python
from .tree import GateError

WORKFLOW = ".github/workflows/product-ci.yml"
SCRIPTS = "native/scripts/"
LISTS = "native/ci/"
# The one list of these tests is the step of the job that starts them.
STARTED = re.compile(r"printf 'scripts/%s\.py\\n'([^|]+)\|")
WORD = re.compile(r"[\w./-]+")
# These take one to four minutes on a busy Mac.
LONG = {"test_native_dev_sources", "test_native_handoff", "test_stage_qualification"}


class LintTest(Step):
    """One file of these tests, started as the job starts it."""

    def files(self):
        return {path: self.gate.tree.files.get(path) for path in self.details["reads"]}

    def tools(self):
        tools = self.gate.tools
        tidy = [tools.describe(*tools.clang_tidy(), "--version")] if TIDY in self.details["reads"] else []
        return [tools.python(), tools.describe("cmake", "--version"), tools.describe("ninja", "--version"), *tools.compiler(), *tidy]

    def perform(self, log):
        tidy = {"CLANG_TIDY": self.gate.tools.clang_tidy()[0]} if TIDY in self.details["reads"] else {}
        self.call(log, *python(f"scripts/{self.details['test']}.py"), folder=self.gate.root / "native", environment=tidy)
        return {}


def started(workflow):
    """The names of the tests in the order of the job."""
    step = STARTED.search(workflow)
    if step is None:
        raise GateError(f"{WORKFLOW} starts the tests of {SCRIPTS} in another way than {STARTED.pattern} reads")
    return step[1].replace("\\\n", " ").split()


def reached(tree, changed):
    """Each test that reads a changed file, with all the files it reads."""
    paths = tree.files.keys() | changed
    sources = {path for path in paths if path.startswith((SCRIPTS, LISTS))}
    texts = tree.texts([WORKFLOW, *sources])
    words = {path: _words(texts.get(path, "")) for path in sources}
    found = {}
    for test in started(texts.get(WORKFLOW, "")):
        own, new = set(), {f"{SCRIPTS}{test}.py"}
        while new:
            own |= new
            named = set().union(*(words.get(path, ()) for path in own))
            new = {path for path in sources if _names_source(named, path)} - own
        if own & changed or _named_files(named, changed - sources):
            found[test] = sorted(own | _named_files(named, paths - sources))
    return found


def _words(text):
    words = set(WORD.findall(text))
    return words | {part for word in words for part in word.split("/")}


def _names_source(words, path):
    """Tell whether a text names a script or what lies in native/ci."""
    name = path.removeprefix(LISTS).partition("/")[0] if path.startswith(LISTS) else path.rpartition("/")[2]
    return name in words or name.endswith(".py") and name.removesuffix(".py") in words


def _named_files(words, paths):
    """The files that a text names with a folder, or by their name or ending beside a folder above them."""
    folders = {folder: not words.isdisjoint(_parts(folder)) for folder in {posixpath.dirname(path) for path in paths}}
    return {path for path in paths if not words.isdisjoint(_with_folders(path))
            or folders[posixpath.dirname(path)] and not words.isdisjoint(_endings(posixpath.basename(path)))}


@functools.lru_cache(maxsize=None)
def _with_folders(path):
    parts = path.split("/")
    return ["/".join(parts[start:]) for start in range(len(parts) - 1)]


@functools.lru_cache(maxsize=None)
def _parts(folder):
    """What names a folder: at least two parts of its path, since one word alone may mean anything."""
    parts = folder.split("/")
    return ["/".join(parts[start:end]) for end in range(2, len(parts) + 1) for start in range(end - 1)]


@functools.lru_cache(maxsize=None)
def _endings(name):
    return [name, *(name[start:] for start, letter in enumerate(name) if letter == ".")]
