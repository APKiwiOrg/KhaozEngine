"""Which script tests reach which files, by the names their text holds."""

import ast
from collections import Counter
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


IMPORT = re.compile(r"^\s*(?:from|import)\s+([\w.]+)", re.M)


def is_docstring(node):
    return isinstance(node, ast.Expr) and isinstance(node.value, ast.Constant)


def words_of(path, text):
    """The words of a script's strings and commands and the modules it imports, without its comments."""
    try:
        tree = ast.parse(text) if path.endswith(".py") else None
    except SyntaxError:
        return set(WORD.findall(text)), set(WORD.findall(text))
    if tree is None:
        code = "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#"))
        return set(WORD.findall(code)), set(IMPORT.findall(code))
    words, modules = set(), set()
    pending = [tree]
    while pending:
        node = pending.pop()
        pending.extend(child for child in ast.iter_child_nodes(node) if not is_docstring(child))
        if isinstance(node, ast.Constant) and isinstance(node.value, str):
            # A sentence that points at a document does not read it.
            words.update(word for word in WORD.findall(node.value) if not (word.endswith(".md") and " " in node.value))
        elif isinstance(node, (ast.Import, ast.ImportFrom)):
            modules.update(alias.name for alias in node.names)
            modules.add(getattr(node, "module", None) or "")
        elif isinstance(node, ast.Call) and getattr(node.func, "id", getattr(node.func, "attr", "")) == "import_module":
            modules.update(argument.value for argument in node.args if isinstance(argument, ast.Constant))
    return words, {part for name in modules for part in (name, *name.split("."))}


class References:
    def __init__(self, tree):
        self.tree = tree
        self.candidates = {path for path in tree.files if path.startswith(FOLDERS)}
        scripts = [path for path in self.candidates if path.endswith(SCRIPT) or path.startswith(".githooks/")]
        self.texts = tree.texts(scripts)
        found = {path: words_of(path, text) for path, text in self.texts.items()}
        self.words = {path: words for path, (words, _) in found.items()}
        self.modules = {path: modules for path, (_, modules) in found.items()}
        self._names, self._modules = {}, {}
        self._common = Counter(map(posixpath.basename, tree.files))
        for path in self.candidates:
            name = posixpath.basename(path)
            self._names.setdefault(name, set()).add(path)
            if name.endswith(".py"):
                self._modules.setdefault(name[:-3], set()).add(path)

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
                # A sentence in a message may end with a file's name.
                pending.extend(self._names.get(word) or self._names.get(word.rstrip("."), ()))
            for module in self.modules.get(current, ()):
                pending.extend(self._modules.get(module, ()))
        return frozenset(reached)

    @functools.lru_cache(maxsize=None)
    def _closure_words(self, path):
        return frozenset().union(*(self.words.get(member, ()) for member in self.closure(path)))

    @functools.lru_cache(maxsize=None)
    def _writes(self, path, folder, base):
        """Tell whether a script or one it uses holds a folder and a name in it, as one path or as parts of one."""
        before = rf"{re.escape(folder)}[\"'\s/\\,]+" if folder else ""
        written = re.compile(before + re.escape(base))
        return any(written.search(self.texts.get(member, "")) for member in self.closure(path))

    def names(self, path, name):
        """Tell whether a script or one it uses names a file, or the top folder of one outside the script folders."""
        if name in self.closure(path):
            return True
        words = self._closure_words(path)
        parent, base = posixpath.split(name)
        # Many folders have a README.md or a CMakeLists.txt, so such a name counts with its folder before it only.
        if base in words and (self._common[base] < 2 or self._writes(path, posixpath.basename(parent), base)):
            return True
        # Only the name of a source file counts, as in Product CI, which runs no script test for a change of code.
        folder = name.partition("/")[0]
        return bool(parent) and folder in words and not (
            name.startswith(FOLDERS) or folder == "native" or name.endswith((".cs", ".md")))

    def inputs(self, path):
        """All a script test may read: what it names, and every file that is neither source code nor an asset."""
        return self.tree.select(lambda name: self.names(path, name) or (
            not native_only(name) and not name.endswith(".cs") and self._is_configuration(name)))

    @staticmethod
    def _is_configuration(name):
        return "/" not in name or name.startswith(FOLDERS) or name.endswith((".csproj", ".props", ".targets", ".slnx"))

    def affected(self, changed, ignored):
        """The script tests a change can reach. A changed script that no test names selects all of them."""
        selected = set()
        for path in changed:
            if ignored(path):
                continue
            readers = {test for test in self.tests if self.names(test, path)}
            if not readers and path.endswith(SCRIPT) and path.startswith(FOLDERS):
                return set(self.tests)
            selected |= readers
        return selected
