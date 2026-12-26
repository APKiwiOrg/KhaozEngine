"""The state all steps share: options, the tree, the native build and the project graph."""

from dataclasses import asdict, dataclass, field
import functools
import json
from pathlib import Path

from .graphics import find_vulkan
from .managed_outputs import ManagedOutputs
from .native_build import Areas, NativeBuild
from .projects import Projects
from .receipts import Receipts
from .references import References
from .rosters import Rosters
from .tools import Tools, host_rid, in_ci
from .tree import GateError, Tree

STATE = "native/out/gate"
GATE_SCRIPTS = ("scripts/native-gate.py", "scripts/native_gate/")


class NeedsBuild(Exception):
    """Something reads the native build folder before the build step of this run has vouched for it."""


@dataclass
class Options:
    base: str = "origin/main"
    final: bool = False
    domains: list = field(default_factory=list)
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
        self.areas = Areas(self.root)
        self.fork = self.tree.fork(options.base)
        self.receipts = Receipts(self.state, self.tree, enabled=options.receipts and not self.ci,
                                 base=self.fork if options.final else None)
        self.preset = self._preset()
        self.unchecked_build = NativeBuild(self.tree, self.areas, self.preset, self.state)
        self.built = False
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

    @property
    def build(self):
        """The native build of this tree. The folder may hold that of another one until the build step ran or stood."""
        if not self.built:
            raise NeedsBuild("the native build folder was read before its step passed")
        return self.unchecked_build

    def trust_build(self):
        """Read the build folder anew after its step passed."""
        self.unchecked_build = NativeBuild(self.tree, self.areas, self.preset, self.state)
        self.built = True
        self.reach.cache_clear()
        self.reached.cache_clear()

    def forget_outside(self):
        """Read again what lies outside Git and what the user added to it."""
        self.outputs = ManagedOutputs(self)
        self.tree = Tree(self.root, self.state, refresh=False)

    @functools.cached_property
    def changed(self):
        return self.tree.changed_since(self.fork)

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
    def rosters(self):
        return Rosters(self)

    @functools.cached_property
    def vulkan(self):
        return find_vulkan(self.state / "vulkan")

    @functools.cached_property
    def domains(self):
        """The domains to build. The folder never loses one, so two runs never rebuild it back and forth."""
        optional = set(self.areas.optional)
        if unknown := set(self.options.domains) - optional:
            raise GateError(f"No native domain {', '.join(sorted(unknown))}. There are {', '.join(sorted(optional))}")
        return sorted((set(self.options.domains) or optional) | optional & set(self.unchecked_build.domains))

    @functools.lru_cache(maxsize=None)
    def reach(self, path):
        return self.build.reach(path)

    @functools.lru_cache(maxsize=None)
    def reached(self, path):
        """The projects a changed path can affect."""
        return self.projects.reached(path, self.reach, self.before)

    def before(self, path):
        return self.tree.before(self.fork, path)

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
