"""Build C++ sources with deliberate faults beside a dev build that is only read, and run its CTest cases on them."""

from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from importlib import import_module
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

import native_break_guards as guards
from native_break_faults import ROOT, ControlFailure
from native_break_runs import LIMIT, clone, copy_outputs, ending_of, first_error, fresh, last_lines, run_limited

sys.path.insert(0, str(ROOT / "native/scripts"))
dev_sources = import_module("check-native-dev-sources")
include_guard = dev_sources.include_guard

DEV_BUILD = dev_sources.DEV_BUILD
GUARDED_SUFFIXES = {".cpp", ".h", ".hpp"}
# CTest would read the result, prepare the environment or order the tests in ways that this tool does not follow.
NOT_FOLLOWED = {"PASS_REGULAR_EXPRESSION", "FAIL_REGULAR_EXPRESSION", "SKIP_REGULAR_EXPRESSION", "SKIP_RETURN_CODE",
                "WILL_FAIL", "ENVIRONMENT_MODIFICATION", "RUN_SERIAL", "RESOURCE_LOCK", "DISABLED",
                "FIXTURES_REQUIRED", "FIXTURES_SETUP", "FIXTURES_CLEANUP", "TIMEOUT_AFTER_MATCH",
                "RESOURCE_GROUPS", "TIMEOUT_SIGNAL_NAME", "TIMEOUT_SIGNAL_GRACE_PERIOD"}
DOCTEST_RESULT = "[doctest] Status:"
MARKS = ("LOADED", "ENDED", "REACHED")
# Every faulted object holds this. It declares the four functions itself, so that it includes nothing before the
# source does, and under other names, because C libraries declare them in different ways.
MARK_HEADER = """#define KHAOZ_BREAK_TEXT(text) #text
#define KHAOZ_BREAK_SYMBOL(prefix, name) KHAOZ_BREAK_TEXT(prefix) name
#ifdef __cplusplus
extern "C" {
#endif
char* khaoz_break_getenv(const char*) __asm__(KHAOZ_BREAK_SYMBOL(__USER_LABEL_PREFIX__, "getenv"));
int khaoz_break_creat(const char*, int) __asm__(KHAOZ_BREAK_SYMBOL(__USER_LABEL_PREFIX__, "creat"));
int khaoz_break_close(int) __asm__(KHAOZ_BREAK_SYMBOL(__USER_LABEL_PREFIX__, "close"));
int khaoz_break_pid(void) __asm__(KHAOZ_BREAK_SYMBOL(__USER_LABEL_PREFIX__, "getpid"));
static void khaoz_break_mark(const char* name) {
    const char* path = khaoz_break_getenv(name);
    char mark[4096];
    if (!path || __builtin_snprintf(mark, sizeof(mark), "%s.%d", path, khaoz_break_pid()) >= (int)sizeof(mark))
        return;
    const int file = khaoz_break_creat(mark, 0600);
    if (file >= 0)
        khaoz_break_close(file);
}
static __attribute__((constructor)) void khaoz_break_loaded(void) { khaoz_break_mark("KHAOZ_NATIVE_BREAK_LOADED"); }
static __attribute__((destructor)) void khaoz_break_ended(void) { khaoz_break_mark("KHAOZ_NATIVE_BREAK_ENDED"); }
#ifdef __cplusplus
}
#endif
"""


def wants_own_build(fault):
    return fault.own_build or fault.source.suffix not in GUARDED_SUFFIXES or not guards.guardable(fault, fault.text())


class DevBuild:
    """The parts of a dev build that a variant takes over. Nothing here writes to its folder."""

    def __init__(self, folder):
        self.folder = folder.resolve()
        self.check_place()
        self.entries = {}
        for entry in dev_sources.read_compile_commands((self.folder / "compile_commands.json").read_bytes()):
            self.entries[dev_sources.object_path(entry, Path(entry["directory"]))] = entry
        # CTest writes a log folder even for a list, so it starts from a folder that only refers to the build.
        with tempfile.TemporaryDirectory() as start:
            (Path(start) / "CTestTestfile.cmake").write_text(f"subdirs({json.dumps(str(self.folder))})\n")
            listing = subprocess.run(["ctest", "--test-dir", start, "--show-only=json-v1"],
                                     check=True, capture_output=True, text=True).stdout
        self.tests = {test["name"]: test for test in json.loads(listing)["tests"] if "command" in test}
        rules = dev_sources.ninja_tool(self.folder, "targets", "all").decode("utf-8")
        linked = set(re.findall(r"^(.+): \S*_LINKER__\S+$", rules, re.M))
        self.links = {(self.folder / entry["output"]).resolve(): entry["command"]
                      for entry in json.loads(dev_sources.ninja_tool(self.folder, "compdb", "-x"))
                      if entry["output"] in linked}

    def check_place(self):
        """Refuse a build whose commands name other paths than the ones that a fault replaces."""
        cache = self.folder / "CMakeCache.txt"
        if not cache.is_file():
            raise ValueError(f"{self.folder} holds no CMake build. Finish a dev build first")
        known = dict(re.findall(r"^(CMAKE_\w+):INTERNAL=(.+)$", cache.read_text(encoding="utf-8"), re.M))
        source = known["CMAKE_HOME_DIRECTORY"]
        if known["CMAKE_CACHEFILE_DIR"] != str(self.folder) or source != str(Path(source).resolve()):
            raise ValueError(f"{self.folder} was moved or configured through a symbolic link. Configure it by its path")
        if not Path(source).is_relative_to(ROOT):
            raise ValueError(f"{self.folder} builds {source} and not this tree")
        if re.search(r"\s", f"{self.folder}{source}"):
            raise ValueError(f"{self.folder} has a space in its path")

    def moved(self, text, place):
        """Return the text with every path of the build in the given place."""
        return re.sub(re.escape(str(self.folder)) + r"(?![^/\s;:,\"'=])", lambda _: str(place), text)

    def properties(self, name):
        return {row["name"]: row["value"] for row in self.tests[name].get("properties", [])}

    def working_folder(self, name):
        return Path(self.properties(name).get("WORKING_DIRECTORY", self.folder))

    def require_tests(self, names):
        if missing := sorted(set(names) - set(self.tests)):
            raise ValueError(f"no such CTest case in {self.folder}: {', '.join(missing)}")
        for name in names:
            properties = self.properties(name)
            if "TIMEOUT" in properties and float(properties["TIMEOUT"]) <= 0:
                raise ValueError(f"{name} has no finite timeout")
            if other := sorted(key for key in NOT_FOLLOWED & properties.keys() if properties[key]):
                raise ValueError(f"{name} sets {', '.join(other)}, which this tool does not follow")

    def programs(self, names):
        """Return the linked files that the tests name, and every linked file for a test that names none."""
        used = set()
        for name in names:
            words = [*self.tests[name]["command"], *self.properties(name).get("ENVIRONMENT", [])]
            parts = {part for word in words for part in re.split(r"[\s;:,\"'=]", word)}
            named = {(self.working_folder(name) / part).resolve() for part in parts}
            used |= self.links.keys() & named or self.links.keys()
        return used

    def require_current(self):
        targets = [path.relative_to(self.folder) for path in self.links]
        if work := dev_sources.unfinished_work(self.folder, targets):
            raise ValueError(f"{work}\n{self.folder} is not up to date with the tree. Finish a dev build first")


class Variant:
    """One set of changed sources, the objects that read them, and a copy of the build that links those objects."""

    def __init__(self, build, folder):
        self.build = build
        self.folder = folder
        self.out = folder / "build"
        self.objects = {}
        self.linked = {}

    def overlay(self, sources):
        """Write the sources beside each other and name them in a file system overlay for Clang."""
        rows = []
        for path, text in sources.items():
            copy = self.folder / "sources" / path.relative_to(ROOT)
            copy.parent.mkdir(parents=True, exist_ok=True)
            copy.write_text(text, encoding="utf-8")
            rows.append({"name": str(path), "type": "file", "external-contents": str(copy)})
        overlay = self.folder / "overlay.yaml"
        overlay.write_text(json.dumps({"version": 0, "use-external-names": False, "roots": rows}), encoding="utf-8")
        return overlay

    def compile(self, sources, jobs):
        """Compile every object that reads a source. Return the sources and the output of each that failed."""
        overlay = self.overlay(sources)
        marks = self.folder / "marks.h"
        marks.write_text(MARK_HEADER, encoding="utf-8")
        read = dev_sources.included_headers(self.build.folder, set(sources))
        affected = [path for path in self.build.entries if read.get(path)]
        unread = set(sources) - {source for path in affected for source in read[path]}
        if unread:
            raise ValueError(f"no object of {self.build.folder} reads {', '.join(map(str, sorted(unread)))}")

        def run(path):
            entry = self.build.entries[path]
            output = self.folder / "objects" / path.relative_to(self.build.folder)
            output.parent.mkdir(parents=True, exist_ok=True)
            options = include_guard.own_options(entry)
            command = [include_guard.compile_arguments(entry, windows=False)[0], "-ivfsoverlay", str(overlay),
                       "-include", str(marks), *options, "-w", "-ferror-limit=0", "-c", "-o", str(output),
                       entry["file"]]
            return output, subprocess.run(command, cwd=entry["directory"], stdout=subprocess.PIPE,
                                          stderr=subprocess.STDOUT, text=True)

        with ThreadPoolExecutor(max_workers=jobs) as pool:
            results = list(zip(affected, pool.map(run, affected)))
        self.objects = {path: output for path, (output, _) in results}
        return [(read[path], result.stdout) for path, (_, result) in results if result.returncode != 0]

    def link(self, programs):
        """Copy the build and link the programs there, with every library between them and the changed objects."""
        copy_outputs(self.build.folder, self.out)
        for path in sorted(programs):
            self.link_one(path)

    def link_one(self, path):
        """Link the output again if it takes a changed object, and return whether it does."""
        if path not in self.build.links:
            return path in self.objects
        if path not in self.linked:
            command = self.build.links[path]
            inputs = {(self.build.folder / word).resolve() for word in command.split() if not word.startswith("-")}
            self.linked[path] = any([self.link_one(part) for part in sorted(inputs - {path})])
            if self.linked[path]:
                subprocess.run(re.sub(r"\S+", self.word, command), shell=True, cwd=self.out, check=True,
                               capture_output=True, text=True)
        return self.linked[path]

    def word(self, match):
        """Return a word of a link command as it is in the copy, which has none of CMake's own folders."""
        if "CMakeFiles/" not in match[0]:
            return self.build.moved(match[0], self.out)
        path = (self.build.folder / match[0]).resolve()
        if not path.exists():
            raise ValueError(f"a link command names {match[0]}, which is not a file of {self.build.folder}")
        return str(self.objects.get(path, path))

    def has_the_code_of(self, other):
        return all(output.read_bytes() == other.objects[path].read_bytes() for path, output in self.objects.items())


def build_faults(build, run, faults, jobs, record):
    names = {test for fault in faults for test in fault.tests}
    build.require_tests(names)
    build.require_current()
    built = {}
    guarded = [fault for fault in faults if not wants_own_build(fault)]
    while guarded:
        variant = Variant(build, run / "guarded")
        numbers = {fault.name: number for number, fault in enumerate(guarded, 1)}
        support = variant.folder / "khaoz_break.hpp"
        variant.folder.mkdir(exist_ok=True)
        support.write_text(guards.support_header(), encoding="utf-8")

        def compile_guards(group, diagnose=False):
            sources = {}
            for path in {fault.source for fault in group}:
                own = [fault for fault in group if fault.source == path]
                sources[path] = guards.guarded_source(own[0].text(), path, own, numbers, support, diagnose)
            return {fault.name for read, output in variant.compile(sources, jobs)
                    for fault in guards.broken_guards(output, [fault for fault in group if fault.source in read])}

        broken = compile_guards(guarded)
        if len(broken) > 1:
            # Give ambiguous errors distinct source names only in a disposable diagnostic compile.
            suspects = [fault for fault in guarded if fault.name in broken]
            broken = compile_guards(suspects, diagnose=True) or broken
        if broken:
            guarded = [fault for fault in guarded if fault.name not in broken]
            continue
        try:
            variant.link(build.programs(names))
            built = {name: (str(variant.out), str(variant.out), number) for name, number in numbers.items()}
        except subprocess.CalledProcessError:
            # The linker cannot tell which guard introduced an undefined symbol. Link those faults individually.
            pass
        break

    alone = [fault for fault in faults if fault.name not in built]
    for index, source in enumerate(dict.fromkeys(fault.source for fault in alone)):
        group = [fault for fault in alone if fault.source == source]
        programs = build.programs({test for fault in group for test in fault.tests})
        clean = Variant(build, run / "clean" / str(index))
        clean.folder.mkdir(parents=True)
        if failures := clean.compile({source: group[0].text()}, jobs):
            raise ControlFailure(f"the sources do not build without a fault. {first_error(failures[0][1])}")
        clean.link(programs)
        for fault in group:
            variant = Variant(build, run / "own" / fault.name)
            variant.folder.mkdir(parents=True)
            if failures := variant.compile({source: fault.broken_text()}, jobs):
                record.add(fault.name, "not built", first_error(failures[0][1]))
            elif variant.has_the_code_of(clean):
                record.add(fault.name, "same code", "the compiler gave what it gives without the fault")
            else:
                try:
                    variant.link(programs)
                    built[fault.name] = str(variant.out), str(clean.out), 0
                except subprocess.CalledProcessError as error:
                    record.add(fault.name, "not built", first_error(error.stderr or error.stdout))
    build.require_current()
    return built


@dataclass(frozen=True)
class TestRun:
    ending: str
    detail: str
    output: str
    loaded: bool
    reached: bool


def run_test(build, run, place, name, number, limit):
    with fresh(run, place) as (scratch, copy, environment):
        folder = build.working_folder(name)
        if folder.is_relative_to(build.folder):
            folder = copy / folder.relative_to(build.folder)
        else:
            clone(folder, scratch / "folder")
            folder = scratch / "folder"
        selector = scratch / "choice"
        selector.write_text(str(number))
        environment.update(PWD=str(folder), KHAOZ_NATIVE_BREAK=str(selector))
        environment.update({f"KHAOZ_NATIVE_BREAK_{mark}": str(scratch / mark) for mark in MARKS})
        for row in build.properties(name).get("ENVIRONMENT", []):
            key, value = build.moved(row, copy).split("=", 1)
            if key.startswith("KHAOZ_NATIVE_BREAK") or environment.get(key) != os.environ.get(key):
                raise ValueError(f"{name} overrides the isolated environment with {key}")
            environment[key] = value
        command = [build.moved(word, copy) for word in build.tests[name]["command"]]
        status, output = run_limited(command, limit, cwd=folder, env=environment)
        ending, detail = ending_of(status, limit)
        loaded = {path.suffix for path in scratch.glob("LOADED.*")}
        if ending in ("passed", "failure") and loaded != {path.suffix for path in scratch.glob("ENDED.*")}:
            ending, detail = "lost", "a process did not finish normally"
        return TestRun(ending, detail, output, bool(loaded), (scratch / "REACHED").exists())


def judge(build, run, fault, places):
    place, clean, number = places
    doubts, touched = [], False
    for test in fault.tests:
        limit = float(build.properties(test).get("TIMEOUT", LIMIT))
        result = run_test(build, run, place, test, number, limit)
        control = run_test(build, run, clean, test, -number, limit)
        reaches = result.reached if number else result.loaded
        touched |= reaches
        if control.ending != "passed":
            return "unclear", f"{test} without the fault, {control.detail}\n{last_lines(control.output)}"
        if result.ending == "passed":
            continue
        if not reaches or not (control.reached if number else control.loaded):
            doubts.append(f"{test}, before it reached the fault")
        elif result.ending == "failure" and DOCTEST_RESULT in control.output and DOCTEST_RESULT not in result.output:
            doubts.append(f"{test}, missing test result")
        elif result.ending in ("failure", fault.expect):
            return "caught", f"{test}, {result.detail}"
        else:
            doubts.append(f"{test}, {result.ending}, {result.detail}")
    if doubts:
        return "unclear", doubts[0]
    return "survived" if touched else "not reached", ", ".join(fault.tests)


def run_faults(build, run, faults, built, record):
    def stamp():
        return {path: path.lstat().st_ctime_ns for path in [build.folder, *build.folder.rglob("*")]}

    before = stamp()
    verdicts = {fault.name: judge(build, run, fault, built[fault.name]) for fault in faults if fault.name in built}
    if stamp() != before:
        raise ValueError(f"a test or another process changed {build.folder}. Check it and rebuild before running again")
    for name, verdict in verdicts.items():
        record.add(name, *verdict)
