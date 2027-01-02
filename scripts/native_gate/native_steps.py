"""Steps that build the native library, run its tests and check it, and the guards of the repository."""

from contextlib import nullcontext
from functools import partial
import math
import os
import re
import shutil
import time

from check_conventions import CHECKS
from required_test_lists import SCRIPT as REQUIRED_NAMES_SCRIPT, input_path as required_names_input

from .compile_sources import CompileSources
from .compiler_answers import CompilerAnswers
from .configure_probes import CAPTURE, SDL, ProbeAnswers
from .native_build import DATABASE
from .object_store import StoreUnusable
from .object_store_folder import LAUNCHER_RECORD, emptied
from .object_tally import ObjectTally
from .receipts import read_json, stamp, write_json
from .sources import include_readers, renew
from .steps import Step, StepFailed, Unfinished, python
from .tools import COMPILE_VARIABLES, result_environment
from .tree import digest, matches

PRESETS = ("native/*Presets.json",)
LISTINGS = (*PRESETS, "native/**/CMakeLists.txt", "native/**/*.cmake")
FORMATTED = ("native/include/**/*.h", "native/src/**/*.h", "native/src/**/*.hpp", "native/src/**/*.c", "native/src/**/*.cpp",
             "native/tests/**/*.c", "native/tests/**/*.cpp")


class NativeCompile(Step):
    """Configure and build the native folder and write the lint database."""

    kind = "build"
    area = "native"
    # A slot is shared, so a build gives it back after a while. A cold one goes on in a heavy place.
    SLICE = 150
    # With so many steps left, recorded builds took ten more minutes or longer.
    COLD = 400

    def outside(self):
        store, why = self.gate.object_store
        return [self.gate.preset, store.key if store else why]

    def tools(self):
        tools = self.gate.tools
        return [tools.describe("cmake", "--version"), tools.describe("ninja", "--version"), *self.compiler(self.gate)]

    @staticmethod
    def compiler(gate):
        """The compiler, and every variable that CMake may take up."""
        return [*gate.tools.compiler(), result_environment(COMPILE_VARIABLES)]

    def receipt(self):
        receipt = super().receipt()
        return receipt if receipt and receipt["data"]["outputs"] == self.gate.build_folder.stamps() else None

    def perform(self, log):
        gate = self.gate
        started = time.monotonic()
        budget = self.SLICE if os.environ.get("BUILD_SLOT_HELD") and not self.gate.heavy else None
        folder = gate.build_folder.folder
        paths = [path for path in gate.tree.files if path.startswith("native/")]
        sources = CompileSources(gate, paths)
        if sources.started:
            sources.resume()
        else:
            doubtful = sources.doubtful()
            if not sources.configure_stands():
                self._forget_configured()
            # Ninja builds everything that its log does not name.
            renew(gate, gate.preset, paths, digest(self.compiler(gate)), list(folder.glob(".ninja_log")),
                  readers=partial(include_readers, gate.tree), doubtful=doubtful)
            sources.begin()
        store, why = self._store()
        tally = ObjectTally(gate.run, store, why)
        with sources.held():
            self._configure(log, folder, store)
            jobs = min(gate.options.jobs, os.cpu_count() or 1)
            target = self.details.get("target")
            targets = ("--target", target) if target else ()
            with store.session(gate.children, gate.temporary) if store else nullcontext({}) as environment:
                if store and emptied(folder):
                    self.call(log, *python("scripts/native_gate/object_store_folder.py", folder), environment=environment)
                left = budget - (time.monotonic() - started) if budget else None
                if budget and left < budget / 3:
                    raise Unfinished("what comes before ninja took the time of this part, so ninja starts in the next one")
                written = log.stat().st_size
                try:
                    self.call(log, "cmake", "--build", "--preset", gate.preset, *targets, "-j", jobs, environment=environment,
                              folder=gate.root / "native", budget=left, watch=partial(self._still_wanted, sources))
                except Unfinished as error:
                    error.cold = self._steps_left(log, written) >= self.COLD
                    raise
                finally:
                    tally.add(log, written)
            if not target:
                self.call(log, *python("native/scripts/check-native-dev-sources.py", "--build", folder, "--database-only"))
                if store:
                    self.call(log, *python("native/scripts/check-worktree-paths.py", "--build", folder))
        if target:
            return {}
        gate.trust_build()
        return {"outputs": gate.built, **tally.data()}

    def _store(self):
        """The store that this compile uses and what the verdict says about it. One that fails its own check is left out."""
        store, why = self.gate.object_store
        try:
            if store:
                why = store.prepare(self.gate.children, self.gate.temporary)
        except StoreUnusable as error:
            return None, str(error)
        return store, why

    @staticmethod
    def _steps_left(log, start):
        """What Ninja had left by its own last count, or no end when it finished nothing."""
        with open(log, "rb") as output:
            output.seek(start)
            counts = re.findall(rb"^\[(\d+)/(\d+)\]", output.read(), re.M)
        return int(counts[-1][1]) - int(counts[-1][0]) if counts else math.inf

    def _still_wanted(self, sources):
        """Refuse to go on when the end would refuse the build. The library of a stage belongs to its files and not to HEAD."""
        sources.check()
        if not self.details.get("target") and self.gate.tree.commit("HEAD") != self.gate.tree.head:
            raise StepFailed("HEAD moved during the native compile, so run it again. It goes on from here.")

    def _configured(self):
        """The records of the last configure, for a working and for a final run."""
        return {kind: self.gate.state / f"configured-{self.gate.preset}{'-final' if kind else ''}.json" for kind in (False, True)}

    def _forget_configured(self):
        for record in self._configured().values():
            record.unlink(missing_ok=True)

    def _configure(self, log, folder, store):
        """Configure from nothing unless the last one still stands, and share SDL probe answers between local builds."""
        gate, final = self.gate, self.gate.options.final
        # Working and final runs share the folder. A final run takes no configure that a working run made or changed.
        records = self._configured()
        files, cache = gate.tree.files, folder / "CMakeCache.txt"

        def settings(kind):
            read = {path: files[path] for path in files if matches(path, LISTINGS if kind else PRESETS)}
            left = [cache.read_text(encoding="utf-8"), stamp(folder / "build.ninja")] if kind else None
            return digest([5, gate.ci, self.compiler(gate), gate.domains, store.options(gate.root) if store else None, read, left])

        if cache.exists() and read_json(records[final]) == settings(final):
            return

        self._forget_configured()
        for name in (CAPTURE, LAUNCHER_RECORD):
            (folder / name).unlink(missing_ok=True)
        probes = ProbeAnswers.for_gate(gate)
        forget_configure(folder)
        hook = gate.root / "scripts/native_gate/sdl_probes.cmake"
        options = [f"-DCMAKE_PROJECT_SDL3_INCLUDE={hook}"] if probes else []
        options += store.options(gate.root) if store else []
        presets = {path: files[path] for path in files if matches(path, PRESETS)}
        compilers = CompilerAnswers(probes.toolchain, presets, gate.domains, gate.root) if probes and probes.toolchain else None
        known = compilers.load(folder) if compilers else []
        options += known
        self.call(log, "cmake", "--preset", gate.preset, *options,
                  f"-DKHAOZ_NATIVE_DOMAINS={';'.join(gate.domains)}", folder=gate.root / "native",
                  environment=probes.environment() if probes else None)
        if probes and ((captured := (folder / CAPTURE).exists()) or compilers and not known):
            current = ProbeAnswers.for_gate(gate)
            if current and current.context == probes.context:
                if captured and not any(path.startswith("native/" + SDL) for path in gate.tree.moved()):
                    probes.publish(folder)
                if compilers and not known:
                    compilers.publish(folder)
        for kind in {False, final}:
            write_json(records[kind], settings(kind))


def forget_configure(folder):
    """Remove all that a configure starts from, and keep the objects, which ninja judges."""
    # cmake --fresh deletes the whole of CMakeFiles, with every object of the top folder.
    # https://cmake.org/cmake/help/latest/manual/cmake.1.html#cmdoption-cmake-fresh
    (folder / "CMakeCache.txt").unlink(missing_ok=True)
    for path in (folder / "CMakeFiles").glob("*"):
        if not path.is_dir():
            path.unlink()
        elif path.suffix != ".dir":
            shutil.rmtree(path)


class NativeTests(Step):
    """The CTest cases of one part, and the roster that names the required ones."""

    area = "native"
    # Every roster of the ctest suite asks for these two, so the part of worlddata runs them as well.
    CORE = "abi[.]AbiHeaderIsC11$|khaoz_native_abi$"

    @property
    def vulkan(self):
        return self.gate.vulkan if self.details["part"] == "vulkan" else None

    def _selection(self):
        """What CTest runs in this part, and what the roster asks for."""
        domains = f"--domains={';'.join(self.gate.domains)}"
        return {
            "vulkan": (["-L", "gpu-driver"], ["--suite", "ctest-gpu", domains]),
            "worlddata": (["-LE", "gpu-driver", "-R", f"^(worlddata[.]|{self.CORE})"], ["--suite", "ctest", "--domains=worlddata"]),
            "others": (["-LE", "gpu-driver", "-E", "^worlddata[.]"],
                       ["--suite", "ctest", domains, "--rid", self.gate.rid, "--without-tests", "worlddata"]),
        }[self.details["part"]]

    def files(self):
        return self.gate.native_code(managed=False)

    def tools(self):
        return [self.gate.tools.describe("ctest", "--version"), *self.gate.tools.compiler()]

    def environment(self):
        return self.vulkan.environment if self.vulkan else {}

    def outside(self):
        return [self.gate.preset, self.vulkan.files if self.vulkan else None]

    def perform(self, log):
        gate = self.gate
        results = log.with_suffix(".xml")
        cases, roster = self._selection()
        # CTest writes its log and the times of the cases where it starts, and the parts can run side by side.
        folder = gate.state / f"ctest-{self.details['part']}-{gate.preset}"
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "CTestTestfile.cmake").write_text(f'subdirs("{gate.build.folder.as_posix()}")\n', encoding="utf-8")
        # The cases that share a shader cache or the window server hold a lock from native/cmake/Doctest.cmake.
        self.call(log, "ctest", "--test-dir", folder, "--timeout", "300", "--output-on-failure", "--no-tests=error",
                  "-j", 4, *cases, "--output-junit", results, environment=self.environment(),
                  folder=gate.root / "native", draws=True)
        self.call(log, *python("native/scripts/check-required-tests.py", results, *roster))
        return {"tests": len(re.findall(r"<testcase\b", results.read_text(encoding="utf-8", errors="replace")))}


class NativeCheck(Step):
    """One of the repository's own checks of the native tree or the built library."""

    kind = "lint"
    area = "native"
    NAMES = ("build flags", "floating point scope", "checkpoint inputs", "native interface", "library interface",
             "generated bindings")

    def tools(self):
        return [self.gate.tools.python(), *self.gate.tools.compiler(), self.gate.tools.dotnet()]

    def outside(self):
        return self.gate.preset

    def _commands(self):
        gate, scripts = self.gate, "native/scripts/"
        folder, domains = gate.build.folder, f"--domains={';'.join(gate.domains)}"
        database = folder / "compile_commands.json"
        plain = folder / DATABASE if gate.hides_includes else database
        return {
            "build flags": [python(scripts + "check-native-build-flags.py", gate.rid, database, domains,
                                   "--test-compile-commands", database)],
            "floating point scope": [python(scripts + "check-native-fp-scope.py", plain, domains, "--tests")],
            "checkpoint inputs": [python(scripts + "check-checkpoint-reads.py", folder)],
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
    """A convention of the repository. Git shows it every file, added or not."""

    kind = "lint"
    area = "all"

    def tools(self):
        return [self.gate.tools.describe("git", "--version"), self.gate.tools.python()]

    def outside(self):
        return self.gate.fork

    def perform(self, log):
        commands = {**CHECKS, "whitespace": ("git", "diff", "--check", self.gate.fork)}
        self.call(log, *commands[self.name], environment=self.gate.tree.environment)
        return {}


class RequiredTestNames(Step):
    """Check that listed xUnit cases still have the names their sources give them."""

    kind = "lint"
    estimated_seconds = 8

    def files(self):
        return {path: blob for path, blob in self.gate.tree.files.items() if required_names_input(path)}

    def tools(self):
        return [self.gate.tools.describe("git", "--version"), self.gate.tools.describe(python(REQUIRED_NAMES_SCRIPT)[0], "--version")]

    def perform(self, log):
        self.call(log, *python(REQUIRED_NAMES_SCRIPT, "--index"), environment=self.gate.tree.environment)
        return {}
