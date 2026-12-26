"""Steps that build the native library, run its tests and check it as a whole."""

import hashlib
import os
import re
import subprocess
import time

from .native_build import native_only
from .receipts import read_json, write_json
from .rosters import ROSTER
from .steps import Step, StepFailed, Unfinished, python
from .tools import COMPILE_VARIABLES, cache_folder, result_environment
from .tree import GateError, digest, is_compiled, matches

ROSTERS = "native/ci/required-ctest/"
PROBE = re.compile(r"^//(?:Test|Have|CHECK|Result|sizeof|STDC).*\n([A-Za-z][A-Za-z0-9_]*):INTERNAL=(.*)$", re.M)
# Only the vendored libraries probe the platform, with the options these files give them.
PROBING = ("native/CMakeLists.txt", "native/CMakePresets.json", "native/src/platform/CMakeLists.txt",
           "native/third_party/**/CMakeLists.txt", "native/third_party/**/*.cmake", "native/third_party/**/*.in")
FORMATTED = ("native/include/**/*.h", "native/src/**/*.h", "native/src/**/*.hpp", "native/src/**/*.c", "native/src/**/*.cpp",
             "native/tests/**/*.c", "native/tests/**/*.cpp")


def native_sources(path):
    """Files the native build and its checks read. Managed code, rosters and tests of the scripts are not among them."""
    name = os.path.basename(path)
    return (path.startswith("native/") and not path.startswith(("native/managed/", "native/ci/"))
            and not path.endswith((".md", ".cs", ".csproj"))
            and not (path.startswith("native/scripts/") and name.startswith("test_")) and path != ROSTER)


class NativeCompile(Step):
    """Configure and build the native folder and write the lint database."""

    kind = "build"
    reads = staticmethod(native_sources)
    # A slot is shared, so a cold build in one gives it back after a while and goes on in the next.
    SLICE = 150

    def read(self):
        gate = self.gate
        inputs = self.base_inputs(gate.tools.describe("cmake", "--version"), gate.tools.describe("ninja", "--version"),
                                  *gate.tools.compiler())
        return inputs.files("native files", gate.tree.select(native_sources)).value("build", [gate.preset, gate.domains])

    def outputs(self):
        build = self.gate.unchecked_build
        return [build.folder / name for name in (
            "build.ninja", ".ninja_deps", "lint/compile_commands.json", *(product.path for product in build.products))]

    def perform(self, log):
        gate = self.gate
        started = time.monotonic()
        budget = self.SLICE if os.environ.get("BUILD_SLOT_HELD") else None
        self._configure(log)
        left = budget - (time.monotonic() - started) if budget else None
        if budget and left < budget / 3:
            raise Unfinished("cmake took the time of this part, so ninja starts in the next one")
        jobs = min(gate.options.jobs, os.cpu_count() or 1)
        self.call(log, "cmake", "--build", "--preset", gate.preset, "-j", jobs, folder=gate.root / "native", budget=left)
        self.call(log, *python("native/scripts/check-native-dev-sources.py", "--build", gate.unchecked_build.folder,
                               "--database-only"))
        gate.trust_build()
        if strangers := gate.build.strangers:
            raise StepFailed(f"it read {', '.join(strangers[:3])}, which Git does not hold")
        return {}

    @staticmethod
    def compiler(gate):
        """The compiler, and every variable that CMake or a probe may take up."""
        return [gate.tools.compiler(), result_environment(COMPILE_VARIABLES)]

    def _configure(self, log):
        gate = self.gate
        record = gate.state / f"configured-{gate.preset}.json"
        wanted = {"preset": gate.tree.files["native/CMakePresets.json"], "domains": gate.domains,
                  "compiler": digest(self.compiler(gate))}
        known = read_json(record) or {}
        folder = gate.unchecked_build.folder
        cached = (folder / "CMakeCache.txt").exists()
        if cached and known == wanted:
            return
        probes = self._probes(wanted)
        # Objects of another compiler look current to ninja, and CMake keeps the flags of the first configuration.
        fresh = ["--fresh"] if cached and known.get("compiler") != wanted["compiler"] else []
        seed = ["-C", probes] if (fresh or not cached) and probes and probes.exists() else []
        self.call(log, "cmake", "--preset", gate.preset, *seed, *fresh,
                  f"-DKHAOZ_NATIVE_DOMAINS={';'.join(gate.domains)}", folder=gate.root / "native")
        if fresh:
            self.call(log, "cmake", "--build", "--preset", gate.preset, "--target", "clean", folder=gate.root / "native")
        write_json(record, wanted)
        if probes and not probes.exists():
            text = (folder / "CMakeCache.txt").read_text(encoding="utf-8")
            lines = [f'set({name} "{value}" CACHE INTERNAL "")\n' for name, value in PROBE.findall(text)]
            probes.parent.mkdir(parents=True, exist_ok=True)
            temporary = probes.with_suffix(f".{os.getpid()}")
            temporary.write_text("".join(lines), encoding="utf-8")
            os.replace(temporary, probes)

    def _probes(self, wanted):
        """Answers of the platform's feature probes, shared by worktrees that would ask the same compiler the same."""
        gate = self.gate
        if not gate.receipts.enabled:
            return None
        listings = gate.tree.select(lambda path: matches(path, PROBING))
        key = digest([wanted["compiler"], gate.domains, gate.rid, gate.tools.describe("cmake", "--version"), listings])
        return cache_folder() / f"probes-{key[:32]}.cmake"


class NativeTests(Step):
    """Every CTest case of the build folder, and the roster that names the required ones."""

    def reads(self, path):
        return native_sources(path) or path.startswith(ROSTERS) or path in self.gate.references.closure(ROSTER)

    def _command(self):
        without = [] if self.gate.vulkan else ["-LE", "gpu-driver"]
        return ["ctest", "--test-dir", str(self.gate.build.folder), "--timeout", "300", "--output-on-failure",
                "--no-tests=error", "-j", "4", *without]

    def _environment(self):
        return self.gate.vulkan.environment if self.gate.vulkan else {}

    def read(self):
        gate = self.gate
        listing = subprocess.run(["ctest", "--test-dir", str(gate.build.folder), "--show-only=json-v1"],
                                 capture_output=True, check=False)
        if listing.returncode != 0:
            raise GateError(f"ctest cannot list the tests of {gate.build.folder}")
        inputs = self.base_inputs(gate.tools.describe("ctest", "--version"), environment=self._environment())
        inputs.value("tests", [self._command(), hashlib.sha256(listing.stdout).hexdigest()])
        inputs.value("programs", gate.build.identities)
        inputs.value("roster", gate.rosters.digest("ctest"))
        inputs.value("graphics", gate.vulkan.files if gate.vulkan else None)
        return inputs.files("fixtures", gate.tree.select(
            lambda path: path.startswith(("native/tests/", "native/src/", ROSTERS))
            and not is_compiled(path) and not path.endswith(".md")))

    def perform(self, log):
        gate = self.gate
        results = log.with_suffix(".xml")
        self.call(log, *self._command(), "--output-junit", results, environment=self._environment(),
                  folder=gate.root / "native")
        self.call(log, *python("native/scripts/check-required-tests.py", results, "--suite", "ctest",
                               f"--domains={';'.join(gate.build.domains)}", "--rid", gate.rid))
        count = len(re.findall(r"<testcase\b", results.read_text(encoding="utf-8", errors="replace")))
        return {"tests": count}


class NativeCheck(Step):
    """One of the repository's own checks of the native tree or the built library."""

    kind = "lint"

    def _commands(self):
        gate = self.gate
        folder = gate.build.folder
        domains = f"--domains={';'.join(gate.build.domains)}"
        database = folder / "compile_commands.json"
        plain = folder / "lint/compile_commands.json" if gate.fast_build else database
        scripts = "native/scripts/"
        return {
            "build flags": [python(scripts + "check-native-build-flags.py", gate.rid, database, domains,
                                   "--test-compile-commands", database)],
            "floating point scope": [python(scripts + "check-native-fp-scope.py", plain, domains, "--tests")],
            "native interface": [python(scripts + "check-native-abi.py", "--source")],
            "library interface": [python(scripts + "check-native-abi.py", "--binary", gate.rid,
                                         folder / gate.build.library, domains)],
            "generated bindings": [["dotnet", "tool", "restore"], ["sh", scripts + "generate-bindings.sh", "--check"]],
        }[self.name]

    def read(self):
        gate = self.gate
        inputs = self.base_inputs(gate.tools.python(), *gate.tools.compiler())
        inputs.value("preset", [gate.preset, gate.build.domains])
        if self.name in ("build flags", "floating point scope"):
            database = (gate.build.folder / "compile_commands.json").read_bytes()
            inputs.value("compile commands", hashlib.sha256(database).hexdigest())
        if self.name == "library interface":
            inputs.value("library", gate.build.identities[gate.build.library])
        return inputs.files("native files", gate.tree.select(self._holds))

    def _holds(self, path):
        code = path.startswith(("native/src/", "native/tests/", "native/third_party/"))
        if code and self.name in ("build flags", "library interface", "generated bindings"):
            return False
        return native_sources(path) or path.startswith("native/managed/") or path == ".config/dotnet-tools.json"

    def reads(self, path):
        """The library and its compile commands stand in the key for the code they come from."""
        return self._holds(path) or self.name in ("build flags", "library interface") and native_sources(path)

    def perform(self, log):
        (self.gate.root / "local-feed").mkdir(exist_ok=True)
        for command in self._commands():
            self.call(log, *command)
        return {}


class RepositoryCheck(Step):
    """A guard over the documents and names of the repository. Git shows it every file, added or not."""

    kind = "lint"

    def read(self):
        gate = self.gate
        inputs = self.base_inputs(gate.tools.describe("git", "--version"))
        if self.name == "whitespace":
            return inputs.value("base", gate.fork).files("changed files", {path: gate.tree.files.get(path) for path in gate.changed})
        return inputs.files("files", gate.tree.select(self.reads))

    def reads(self, path):
        if self.name == "doc versions":
            return path.endswith(".md") or not native_only(path) and not path.endswith(".cs")
        return True

    def perform(self, log):
        commands = {"whitespace": ["git", "diff", "--check", self.gate.fork], "doc versions": ["bash", "scripts/check-doc-versions.sh"]}
        self.call(log, *commands.get(self.name, ["sh", f"scripts/check-{self.name}.sh", "--tree"]),
                  environment=self.gate.tree.environment)
        return {}


class ScriptTest(Step):
    """One test of the repository's scripts."""

    def read(self):
        gate = self.gate
        files = gate.references.inputs(self.name)
        inputs = self.base_inputs(gate.tools.python(), *gate.tools.named(gate.references.closure_words(self.name)))
        return inputs.files("files", files).value("files not added to Git", sorted(files.keys() - gate.tree.tracked))

    def reads(self, path):
        return self.name in self.gate.references.readers(path, self.gate.projects)

    def perform(self, log):
        gate = self.gate
        (gate.root / "local-feed").mkdir(exist_ok=True)
        self.call(log, *(python(self.name) if self.name.endswith(".py") else ["sh", self.name]))
        return {}
