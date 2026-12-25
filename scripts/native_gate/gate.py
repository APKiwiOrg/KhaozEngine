"""The state all steps share: options, the tree, the native build and the project graph."""

from dataclasses import asdict, dataclass, field
import functools
import json
from pathlib import Path
import re

from .graphics import find_vulkan
from .managed_outputs import ManagedOutputs
from .native_build import Areas, NativeBuild
from .projects import Projects
from .receipts import Receipts
from .references import References
from .rosters import Rosters
from .tools import Tools, host_rid, in_ci
from .tree import GateError, Tree

GATE_SCRIPTS = ("scripts/native-gate.py", "scripts/native_gate/")


@dataclass
class Options:
    base: str = "origin/main"
    final: bool = False
    domains: list = field(default_factory=list)
    skip: list = field(default_factory=list)
    receipts: bool = True
    known_failures: str = ""
    faults: list = field(default_factory=list)
    jobs: int = 8

    def record(self):
        return asdict(self)


class Gate:
    def __init__(self, root, options, run="manual"):
        self.root = Path(root).resolve()
        self.options = options
        self.ci = in_ci()
        self.rid = host_rid()
        self.state = self.root / "native/out/gate"
        self.run = self.state / "runs" / run
        self.tree = Tree(self.root)
        self.tools = Tools(self.root)
        self.areas = Areas(self.root)
        self.fork = self.tree.fork(options.base)
        self.changed = self.tree.changed_since(self.fork)
        self.receipts = Receipts(self.state, self.tree, enabled=options.receipts and not self.ci,
                                 base=self.fork if options.final else None)
        self.preset = self._preset()
        self.build = NativeBuild(self.tree, self.areas, self.preset, self.state)
        self.outputs = ManagedOutputs(self)
        self.children = None

    def _preset(self):
        recipe = json.loads((self.root / "native/ci/build-recipe.json").read_text(encoding="utf-8"))
        ordinary = recipe["shipping"][self.rid]["preset"]
        presets = json.loads((self.root / "native/CMakePresets.json").read_text(encoding="utf-8"))["configurePresets"]
        fast = f"{ordinary}-dev"
        # The precompiled headers of the dev preset hide a missing include, so its build is never final evidence.
        if self.options.final or self.ci or fast not in {preset["name"] for preset in presets}:
            return ordinary
        return fast

    @property
    def fast_build(self):
        return self.preset.endswith("-dev")

    @functools.cached_property
    def scripts(self):
        return self.tree.select(lambda path: path.startswith(GATE_SCRIPTS))

    @functools.cached_property
    def projects(self):
        return Projects(self.tree, self.areas)

    @functools.cached_property
    def references(self):
        return References(self.tree)

    @functools.cached_property
    def vulkan(self):
        return find_vulkan(self.state / "vulkan")

    @functools.cached_property
    def domains(self):
        """The domains to build. The folder never loses one, so two runs never rebuild it back and forth."""
        wanted = set(self.options.domains or self.areas.optional)
        if unknown := wanted - set(self.areas.optional):
            raise GateError(f"No native domain {', '.join(sorted(unknown))}. There are {', '.join(self.areas.optional)}")
        if self.options.final:
            for path in self.changed:
                wanted |= self.reach(path)[0] if self.reach(path) else set(self.areas.optional)
        wanted |= set(self.build.domains)
        pending = list(wanted)
        while pending:
            listing = self.root / f"native/src/{pending.pop()}/CMakeLists.txt"
            text = listing.read_text(encoding="utf-8") if listing.exists() else ""
            for needed in re.findall(r'if\(NOT "(\w+)" IN_LIST KHAOZ_NATIVE_DOMAINS\)\s*message\(FATAL_ERROR', text):
                if needed not in wanted:
                    wanted.add(needed)
                    pending.append(needed)
        return sorted(wanted & set(self.areas.optional))

    @functools.lru_cache(maxsize=None)
    def reach(self, path):
        return self.build.reach(path)

    @functools.cached_property
    def known_failures(self):
        """Tests a caller expects to fail on this machine, by step or suite, each with the text its failure must hold."""
        known = {}
        if self.options.known_failures:
            text = Path(self.options.known_failures).read_text(encoding="utf-8")
            for line in filter(None, map(str.strip, text.splitlines())):
                if not line.startswith("#"):
                    step, separator, rest = line.partition(": ")
                    if not separator:
                        raise GateError(f"{self.options.known_failures}: a line needs a step, a colon and a test: {line}")
                    name, _, message = rest.partition(" => ")
                    known.setdefault(step.strip(), []).append([name.strip(), message.strip()])
        return known

    def expects_failure(self, step, test, message=None):
        return any((test == name or test.endswith("." + name)) and (message is None or text in message)
                   for name, text in self.known_failures.get(step, ()))

    def renew_build(self):
        """Read the build folder again after a build changed it."""
        self.build = NativeBuild(self.tree, self.areas, self.preset, self.state)
        self.reach.cache_clear()

    @functools.cached_property
    def rosters(self):
        return Rosters(self)

    def before(self, path):
        return self.tree.before(self.fork, path)
