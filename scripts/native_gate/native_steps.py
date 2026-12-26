"""Steps that build the native library, run its tests and check it, and those of the repository's own scripts."""

import os
import re
import time

from .native_build import DATABASE
from .receipts import read_json, write_json
from .sources import renew
from .steps import Step, StepFailed, Unfinished, python
from .tools import COMPILE_VARIABLES, cache_folder, result_environment
from .tree import digest, matches

PROBE = re.compile(r"^//(?:Test|Have|CHECK|Result|sizeof|STDC).*\n([A-Za-z][A-Za-z0-9_]*):INTERNAL=(.*)$", re.M)
# Only the vendored libraries probe the platform, with the options these files give them.
PROBING = ("native/CMakeLists.txt", "native/CMakePresets.json", "native/src/platform/CMakeLists.txt",
           "native/third_party/**/CMakeLists.txt", "native/third_party/**/*.cmake", "native/third_party/**/*.in")
LISTINGS = ("native/*Presets.json", "native/**/CMakeLists.txt", "native/**/*.cmake")
FORMATTED = ("native/include/**/*.h", "native/src/**/*.h", "native/src/**/*.hpp", "native/src/**/*.c", "native/src/**/*.cpp",
             "native/tests/**/*.c", "native/tests/**/*.cpp")


class NativeCompile(Step):
    """Configure and build the native folder and write the lint database."""

    kind = "build"
    area = "native"
    # A slot is shared, so a cold build in one gives it back after a while and goes on in the next.
    SLICE = 150

    def outside(self):
        return self.gate.preset

    def tools(self):
        tools = self.gate.tools
        return [tools.describe("cmake", "--version"), tools.describe("ninja", "--version"), *self.compiler(self.gate)]

    @staticmethod
    def compiler(gate):
        """The compiler, and every variable that CMake or a probe may take up."""
        return [*gate.tools.compiler(), result_environment(COMPILE_VARIABLES)]

    def receipt(self):
        receipt = super().receipt()
        return receipt if receipt and receipt["data"]["outputs"] == self.gate.build_folder.stamps() else None

    def perform(self, log):
        gate = self.gate
        started = time.monotonic()
        budget = self.SLICE if os.environ.get("BUILD_SLOT_HELD") else None
        folder = gate.build_folder.folder
        # Ninja builds everything that its log does not name.
        renew(gate, gate.preset, [path for path in gate.tree.files if path.startswith("native/")], digest(self.compiler(gate)),
              list(folder.glob(".ninja_log")))
        self._configure(log, folder)
        left = budget - (time.monotonic() - started) if budget else None
        if budget and left < budget / 3:
            raise Unfinished("cmake took the time of this part, so ninja starts in the next one")
        jobs = min(gate.options.jobs, os.cpu_count() or 1)
        self.call(log, "cmake", "--build", "--preset", gate.preset, "-j", jobs, folder=gate.root / "native", budget=left)
        self.call(log, *python("native/scripts/check-native-dev-sources.py", "--build", folder, "--database-only"))
        gate.trust_build()
        if strangers := gate.build.strangers:
            raise StepFailed(f"it read {', '.join(strangers[:3])}, which Git does not hold")
        return {"outputs": gate.built}

    def _configure(self, log, folder):
        """CMake keeps what its cache holds, so other listings, presets or compilers start with an empty one."""
        gate = self.gate
        record = gate.state / f"configured-{gate.preset}.json"
        files = gate.tree.files
        wanted = digest([self.compiler(gate), gate.domains, {path: files[path] for path in files if matches(path, LISTINGS)}])
        cached = (folder / "CMakeCache.txt").exists()
        if cached and read_json(record) == wanted:
            return
        probes = self._probes()
        self.call(log, "cmake", "--preset", gate.preset, *(["-C", probes] if probes and probes.exists() else []),
                  *(["--fresh"] if cached else []), f"-DKHAOZ_NATIVE_DOMAINS={';'.join(gate.domains)}", folder=gate.root / "native")
        write_json(record, wanted)
        if probes and not probes.exists():
            text = (folder / "CMakeCache.txt").read_text(encoding="utf-8")
            lines = [f'set({name} "{value}" CACHE INTERNAL "")\n' for name, value in PROBE.findall(text)]
            probes.parent.mkdir(parents=True, exist_ok=True)
            temporary = probes.with_suffix(f".{os.getpid()}")
            temporary.write_text("".join(lines), encoding="utf-8")
            os.replace(temporary, probes)

    def _probes(self):
        """Answers of the platform's feature probes, shared by worktrees that would ask the same compiler the same."""
        gate = self.gate
        if not gate.receipts.enabled:
            return None
        listings = {path: content for path, content in gate.tree.files.items() if matches(path, PROBING)}
        key = digest([self.tools(), gate.domains, gate.rid, listings])
        return cache_folder() / f"probes-{key[:32]}.cmake"


class NativeTests(Step):
    """Every CTest case of the build folder, and the roster that names the required ones."""

    area = "native"

    def files(self):
        return self.gate.native_code(managed=False)

    def tools(self):
        return [self.gate.tools.describe("ctest", "--version"), *self.gate.tools.compiler()]

    def environment(self):
        return self.gate.vulkan.environment if self.gate.vulkan else {}

    def outside(self):
        return [self.gate.preset, self.gate.vulkan.files if self.gate.vulkan else None]

    def perform(self, log):
        gate = self.gate
        results = log.with_suffix(".xml")
        without = [] if gate.vulkan else ["-LE", "gpu-driver"]
        self.call(log, "ctest", "--test-dir", gate.build.folder, "--timeout", "300", "--output-on-failure", "--no-tests=error",
                  "-j", "4", *without, "--output-junit", results, environment=self.environment(), folder=gate.root / "native")
        self.call(log, *python("native/scripts/check-required-tests.py", results, "--suite", "ctest",
                               f"--domains={';'.join(gate.domains)}", "--rid", gate.rid))
        return {"tests": len(re.findall(r"<testcase\b", results.read_text(encoding="utf-8", errors="replace")))}


class NativeCheck(Step):
    """One of the repository's own checks of the native tree or the built library."""

    kind = "lint"
    area = "native"
    NAMES = ("build flags", "floating point scope", "native interface", "library interface", "generated bindings")

    def tools(self):
        return [self.gate.tools.python(), *self.gate.tools.compiler(), self.gate.tools.dotnet()]

    def outside(self):
        return self.gate.preset

    def _commands(self):
        gate, scripts = self.gate, "native/scripts/"
        folder, domains = gate.build.folder, f"--domains={';'.join(gate.domains)}"
        database = folder / "compile_commands.json"
        plain = folder / DATABASE if gate.preset.endswith("-dev") else database
        return {
            "build flags": [python(scripts + "check-native-build-flags.py", gate.rid, database, domains,
                                   "--test-compile-commands", database)],
            "floating point scope": [python(scripts + "check-native-fp-scope.py", plain, domains, "--tests")],
            "native interface": [python(scripts + "check-native-abi.py", "--source")],
            "library interface": [python(scripts + "check-native-abi.py", "--binary", gate.rid,
                                         gate.build.product("khaoz_native"), domains)],
            "generated bindings": [["dotnet", "tool", "restore"], ["sh", scripts + "generate-bindings.sh", "--check"]],
        }[self.name]

    def perform(self, log):
        (self.gate.root / "local-feed").mkdir(exist_ok=True)
        for command in self._commands():
            self.call(log, *command)
        return {}


class RepositoryCheck(Step):
    """A guard over the documents and names of the repository. Git shows it every file, added or not."""

    kind = "lint"
    area = "all"

    def tools(self):
        return [self.gate.tools.describe("git", "--version")]

    def outside(self):
        return self.gate.fork

    def perform(self, log):
        commands = {"whitespace": ["git", "diff", "--check", self.gate.fork], "doc versions": ["bash", "scripts/check-doc-versions.sh"]}
        self.call(log, *commands.get(self.name, ["sh", f"scripts/check-{self.name}.sh", "--tree"]),
                  environment=self.gate.tree.environment)
        return {}


class ScriptTest(Step):
    """One test of the repository's scripts."""

    def files(self):
        gate = self.gate
        return {path: content for path, content in gate.tree.files.items()
                if not gate.is_prose(path) and not gate.projects.owner(path) and not gate.reaches_managed(path)}

    def tools(self):
        return [self.gate.tools.python(), *self.gate.tools.scripting()]

    def perform(self, log):
        (self.gate.root / "local-feed").mkdir(exist_ok=True)
        self.call(log, *(python(self.name) if self.name.endswith(".py") else ["sh", self.name]))
        return {}
