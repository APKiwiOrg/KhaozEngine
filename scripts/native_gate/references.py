"""Which script tests reach which files, by the names their text holds."""

import functools
import posixpath
import re

from .native_build import native_only

FOLDERS = ("scripts/", "native/scripts/", "native/ci/", ".github/", ".githooks/", ".claude/", ".codex/", "build/")
SCRIPT = (".py", ".sh", ".ps1", ".pl")
WORD = re.compile(r"[A-Za-z0-9_.-]+")
WORKFLOW = ".github/workflows/product-ci.yml"
BUILT_SUITE = re.compile(r"^[ \t]*(?:\w+ )?dotnet (?:test|vstest)\b[^\n]*(?:\\\n[^\n]*)*--no-build", re.M)
REGISTERED = re.compile(r"^\s*(?:sh|bash|python3?)(?: -B)? (?:native/)?(scripts/(?:tests/|test_)\S+)[ \t]*(\S.*)?$", re.M)


def is_script_test(path):
    name = posixpath.basename(path)
    return (path.startswith("scripts/tests/") and name.endswith((".test.py", ".test.sh"))
            or path.startswith("native/scripts/test_") and name.endswith(".py"))


class References:
    def __init__(self, tree):
        self.tree = tree
        self.candidates = {path for path in tree.files if path.startswith(FOLDERS)}
        scripts = [path for path in self.candidates if path.endswith(SCRIPT) or path.startswith(".githooks/")]
        self.texts = tree.texts(scripts)
        self.words = {path: set(WORD.findall(text)) for path, text in self.texts.items()}
        self._names = {}
        for path in self.candidates:
            name = posixpath.basename(path)
            self._names.setdefault(name, set()).add(path)
            if name.endswith(".py"):
                self._names.setdefault(name[:-3], set()).add(path)

    @functools.cached_property
    def tests(self):
        return sorted(path for path in self.candidates if is_script_test(path))

    @functools.cached_property
    def elsewhere(self):
        """Tests that need arguments, a tool or a built suite that only another place provides."""
        reasons = {}
        for name, arguments in REGISTERED.findall(self.tree.texts([WORKFLOW]).get(WORKFLOW, "")):
            path = name if name.startswith("scripts/tests/") else f"native/{name}"
            if arguments and not arguments.startswith(("|", "&", ";")):
                reasons[path] = "Product CI gives it arguments"
        for path in self.tests:
            if BUILT_SUITE.search(self.texts.get(path, "")):
                reasons.setdefault(path, "it reads a suite that must be built first")
        return reasons

    @functools.lru_cache(maxsize=None)
    def closure(self, path):
        """The script and every file it names, directly or through another script."""
        reached, pending = set(), [path]
        while pending:
            current = pending.pop()
            if current in reached:
                continue
            reached.add(current)
            for word in self.words.get(current, ()):
                pending.extend(self._names.get(word, ()))
                if word.endswith("."):
                    pending.extend(self._names.get(word.rstrip("."), ()))
        return frozenset(reached)

    @functools.lru_cache(maxsize=None)
    def _closure_words(self, path):
        return frozenset().union(*(self.words.get(member, ()) for member in self.closure(path)))

    def names(self, path, name):
        """Tell whether a script or one it uses names a file, or the top folder of one outside the script folders."""
        words = self._closure_words(path)
        base = posixpath.basename(name)
        if base in words or name in self.closure(path) or (base.endswith(".py") and base[:-3] in words):
            return True
        folder, separator, _ = name.partition("/")
        return bool(separator) and folder in words and not name.startswith(FOLDERS) and folder != "native"

    def inputs(self, path):
        """All a script test may read: what it names, and every file that is neither source code nor an asset."""
        return self.tree.select(lambda name: self.names(path, name) or (
            not native_only(name) and not name.endswith(".cs") and self._is_configuration(name)))

    @staticmethod
    def _is_configuration(name):
        return "/" not in name or name.startswith(FOLDERS) or name.endswith((".csproj", ".props", ".targets", ".slnx"))

    def affected(self, changed):
        """The script tests a change can reach. A changed script that no test names selects all of them."""
        selected = set()
        for path in changed:
            readers = {test for test in self.tests if self.names(test, path)}
            if not readers and path.endswith(SCRIPT) and path.startswith(FOLDERS):
                return set(self.tests)
            selected |= readers
        return selected
