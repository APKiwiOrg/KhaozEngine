"""The Python tests that the native lint job of Product CI starts, chosen by the files they read."""

import re

from .steps import Step, python
from .tree import GateError

WORKFLOW = ".github/workflows/product-ci.yml"
SCRIPTS = "native/scripts/"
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
        return [tools.python(), tools.describe("cmake", "--version"), tools.describe("ninja", "--version"), *tools.compiler()]

    def perform(self, log):
        self.call(log, *python(f"scripts/{self.details['test']}.py"), folder=self.gate.root / "native")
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
    scripts = {path for path in paths if path.startswith(SCRIPTS)}
    texts = tree.texts([WORKFLOW, *scripts])
    words = {path: _words(texts.get(path, "")) for path in scripts}
    found = {}
    for test in started(texts.get(WORKFLOW, "")):
        own, new = set(), {f"{SCRIPTS}{test}.py"}
        while new:
            own |= new
            named = set().union(*(words.get(path, ()) for path in own))
            new = {path for path in scripts if _names_script(named, path)} - own
        if own & changed or any(_names_file(named, path) for path in changed):
            found[test] = sorted(own.union(path for path in paths if _names_file(named, path)))
    return found


def _words(text):
    words = set(WORD.findall(text))
    return words | {part for word in words for part in word.split("/")}


def _names_script(words, path):
    name = path.rpartition("/")[2]
    return name in words or name.endswith(".py") and name.removesuffix(".py") in words


def _names_file(words, path):
    """Tell whether a text names what lies in native/ci, or any other file together with a folder."""
    parts = path.split("/")
    if path.startswith("native/ci/"):
        return parts[2] in words
    return not path.startswith(SCRIPTS) and any("/".join(parts[start:]) in words for start in range(len(parts) - 1))
