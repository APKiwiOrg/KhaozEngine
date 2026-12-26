"""The state all steps share: options, the tree and its areas, the native build and the project graph."""

from dataclasses import asdict, dataclass, field
import functools
import json
from pathlib import Path
import re

from .graphics import find_vulkan
from .native_build import NativeBuild
from .projects import INTEROP, Projects
from .receipts import Receipts, read_json, write_json
from .rosters import Rosters
from .tools import Tools, host_rid, in_ci
from .tree import GateError, Tree, digest, is_compiled, matches

STATE = "native/out/gate"
GATE_SCRIPTS = ("scripts/native-gate.py", "scripts/native_gate/")
NATIVE = ("native/", "build/", ".config/dotnet-tools.json", *GATE_SCRIPTS)
SCRIPTS = ("scripts/", "native/scripts/", "native/ci/", ".github/", ".githooks/", ".claude/", ".codex/")
# Native files that only the native checks and tests read. A managed test may load a fixture.
NATIVE_ONLY = ("native/scripts/", "native/ci/", "native/.clang-")
COMMENT = re.compile(r'''(R"([^()\\\s]*)\(.*?\)\2"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])+')|//[^\n]*|/\*.*?\*/''', re.S)


def without_comments(text):
    """The lines of a C or C++ file that hold code."""
    lines = COMMENT.sub(lambda match: match[1] or " ", text).splitlines()
    return [line.rstrip() for line in lines if line.strip()]


@dataclass
class Options:
    base: str = "origin/main"
    final: bool = False
    skip: list = field(default_factory=list)
    receipts: bool = True
    known_failures: str = ""
    jobs: int = 8

    def record(self):
        return asdict(self)


class Gate:
    def __init__(self, root, options, run, refresh=True):
        self.root = Path(root).resolve()
        self.options = options
        self.ci = in_ci()
        self.rid = host_rid()
        self.state = self.root / STATE
        self.run = self.state / "runs" / run
        self.tree = Tree(self.root, self.state, refresh)
        self.tools = Tools(self.root)
        self.fork = self.tree.fork(options.base)
        self.receipts = Receipts(self.state / "receipts", options.receipts and not self.ci,
                                 self.tree.commit_time(self.fork) if options.final else 0)
        self.preset = self._preset()
        self.build_folder = NativeBuild(self.tree, self.preset)
        self.built = None
        self.children = None

    def _preset(self):
        recipe = json.loads((self.root / "native/ci/build-recipe.json").read_text(encoding="utf-8"))
        ordinary = recipe["shipping"][self.rid]["preset"]
        presets = json.loads((self.root / "native/CMakePresets.json").read_text(encoding="utf-8"))["configurePresets"]
        fast = f"{ordinary}-dev"
        # The precompiled headers of the dev preset hide a missing include, so its build is never evidence.
        if self.options.final or self.ci or fast not in {preset["name"] for preset in presets}:
            return ordinary
        return fast

    @property
    def build(self):
        """The native build of this tree. The folder may hold that of another one until the build step ran or stood."""
        if self.built is None:
            raise GateError("The native build folder was read before its step passed")
        return self.build_folder

    def trust_build(self, stamps=None):
        """Read the build folder anew after its step passed."""
        self.build_folder = NativeBuild(self.tree, self.preset)
        self.built = stamps or self.build_folder.stamps()

    @functools.cached_property
    def changed(self):
        return self.tree.changed_since(self.fork)

    @functools.cached_property
    def scripts(self):
        return {path: content for path, content in self.tree.files.items() if path.startswith(GATE_SCRIPTS)}

    @functools.cached_property
    def projects(self):
        return Projects(self.tree)

    @functools.cached_property
    def rosters(self):
        return Rosters(self)

    @functools.cached_property
    def vulkan(self):
        return find_vulkan(self.state / "vulkan")

    @functools.cached_property
    def domains(self):
        rows = (self.root / "native/areas.txt").read_text(encoding="utf-8").splitlines()
        return sorted({row.split()[1] for row in rows} - {"core"})

    @functools.cached_property
    def _scope(self):
        """The patterns of the repository's own rules for what a change reaches."""
        rows = {}
        for line in (self.root / ".github/ci-scope.txt").read_text(encoding="utf-8").splitlines():
            name, _, patterns = line.partition(":")
            rows.setdefault(name.strip(), []).extend(patterns.split())
        return rows

    @functools.lru_cache(maxsize=None)
    def is_prose(self, path):
        """Tell whether a file is a document that no test reads. A final run counts only those the repository names."""
        return (path.endswith(".md") and not matches(path, [*self._scope["full"], *self._scope["tooling"]], anywhere=True)
                and (not self.options.final or matches(path, self._scope["ignore"])))

    @functools.lru_cache(maxsize=None)
    def is_tooling(self, path):
        """Tell whether a file reaches the script tests alone."""
        return path.startswith(SCRIPTS) or (matches(path, self._scope["tooling"], anywhere=True)
                                            and not matches(path, self._scope["full"], anywhere=True))

    @functools.lru_cache(maxsize=None)
    def area(self, name):
        """A digest of every file of the native area, of the tree without its prose, or of all there is."""
        accept = {"native": lambda path: path.startswith(NATIVE) and not self.is_prose(path),
                  "tree": lambda path: not self.is_prose(path), "all": lambda path: True}[name]
        return digest({path: content for path, content in self.tree.files.items() if accept(path)})

    @staticmethod
    def reaches_managed(path):
        """Tell whether a native file can change what managed code loads."""
        inside = path.startswith("native/") and not path.startswith(NATIVE_ONLY) and not path.endswith((".md", ".cs", ".csproj"))
        return inside and ("/tests/" not in path or "fixture" in path.rpartition("/")[2])

    @functools.lru_cache(maxsize=None)
    def native_code(self, managed):
        """A digest of the native files without their comments, all of them or those that managed code can load."""
        paths = [path for path in self.tree.files if self.reaches_managed(path)
                 or not managed and path.startswith("native/") and not path.endswith(".md")]
        cache = self.state / "code.json"
        known = read_json(cache) or {}
        own = [path for path in paths if is_compiled(path) and not path.startswith("native/third_party/")]
        code = {path: known.get(self.tree.files[path]) for path in own}
        if missing := [path for path, content in code.items() if content is None]:
            for path, text in self.tree.texts(missing).items():
                code[path] = digest(without_comments(text))
            write_json(cache, {self.tree.files[path]: content for path, content in code.items()} | known)
        return digest({path: code.get(path) or self.tree.files[path] for path in paths})

    def managed_files(self, projects):
        """What a working run holds in the key of managed projects: their folders, shared files and the native code."""
        members = set().union(*map(self.projects.closure, projects))
        files = {path: content for path, content in self._managed_files.items() if self.projects.owner(path) in (None, *members)}
        return [files, self.native_code(managed=True) if INTEROP in members else None]

    @functools.cached_property
    def _managed_files(self):
        return {path: content for path, content in self.tree.files.items()
                if self.projects.owner(path) or not (path.startswith("native/") or self.is_tooling(path) or self.is_prose(path))}

    @functools.cached_property
    def known_failures(self):
        """Tests a caller expects to fail on this machine, by step or suite, each with the text its failure must hold."""
        known = {}
        if self.options.known_failures:
            text = Path(self.options.known_failures).read_text(encoding="utf-8")
            for line in filter(None, map(str.strip, text.splitlines())):
                if not line.startswith("#"):
                    step, _, rest = line.partition(": ")
                    name, _, message = map(str.strip, rest.partition(" => "))
                    if not (step and name and message):
                        raise GateError(f"{self.options.known_failures}: a line reads 'step: test => text of the failure': {line}")
                    known.setdefault(step.strip(), []).append([name, message])
        return known

    def expects_failure(self, step, test, message=None):
        return any((test == name or test.endswith("." + name)) and (message is None or text in message)
                   for name, text in self.known_failures.get(step, ()))
