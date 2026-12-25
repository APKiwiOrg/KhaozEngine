"""Build C++ sources with deliberate faults beside a dev build that is only read, and run its CTest cases on them."""

from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from importlib import import_module
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

import native_break_guards as guards
from native_break_faults import CONTROL, ROOT, ControlFailure
from native_break_runs import (CONTROL_LIMIT, clone, copy_outputs, ending_of, first_error, last_lines, limit_for,
                               run_limited)

sys.path.insert(0, str(ROOT / "native/scripts"))
dev_sources = import_module("check-native-dev-sources")
include_guard = dev_sources.include_guard

DEV_BUILD = dev_sources.DEV_BUILD
GUARDED_SUFFIXES = {".cpp", ".h", ".hpp"}
# CTest would read the result, prepare the environment or order the tests in ways that this tool does not follow.
NOT_FOLLOWED = {"PASS_REGULAR_EXPRESSION", "FAIL_REGULAR_EXPRESSION", "SKIP_REGULAR_EXPRESSION", "SKIP_RETURN_CODE",
                "WILL_FAIL", "ENVIRONMENT_MODIFICATION", "RUN_SERIAL", "RESOURCE_LOCK"}
DOCTEST_RESULT = "[doctest] Status:"
MARKS = ("LOADED", "ENDED", "REACHED")
# Every faulted object holds this. It declares the three functions itself, so that it includes nothing before the
# source does, and under other names, because C libraries declare them in different ways.
MARK_HEADER = """#define KHAOZ_BREAK_TEXT(text) #text
#define KHAOZ_BREAK_SYMBOL(prefix, name) KHAOZ_BREAK_TEXT(prefix) name
#ifdef __cplusplus
extern "C" {
#endif
char* khaoz_break_getenv(const char*) __asm__(KHAOZ_BREAK_SYMBOL(__USER_LABEL_PREFIX__, "getenv"));
int khaoz_break_creat(const char*, int) __asm__(KHAOZ_BREAK_SYMBOL(__USER_LABEL_PREFIX__, "creat"));
int khaoz_break_close(int) __asm__(KHAOZ_BREAK_SYMBOL(__USER_LABEL_PREFIX__, "close"));
static void khaoz_break_mark(const char* name) {
    const char* path = khaoz_break_getenv(name);
    const int file = path ? khaoz_break_creat(path, 0600) : -1;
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


def guarded_variant(build, folder, faults, programs, jobs):
    """Compile the faults once behind their guards. Return the variant and the names a guard broke the build for."""
    unguarded = []
    while faults:
        variant = Variant(build, folder)
        numbers = {fault.name: number for number, fault in enumerate(faults, 1)}
        support = folder / "khaoz_break.hpp"
        folder.mkdir(parents=True, exist_ok=True)
        support.write_text(guards.support_header([CONTROL, *numbers]), encoding="utf-8")
        sources = {}
        for path in sorted({fault.source for fault in faults}):
            own = [fault for fault in faults if fault.source == path]
            sources[path] = guards.guarded_source(path.read_text(encoding="utf-8"), path, own, numbers, support)
        broken = {fault.name for read, output in variant.compile(sources, jobs)
                  for fault in guards.broken_guards(output, [fault for fault in faults if fault.source in read])}
        if not broken:
            variant.link(programs)
            return variant, unguarded
        unguarded.extend(sorted(broken))
        faults = [fault for fault in faults if fault.name not in broken]
    return None, unguarded


def build_guarded(build, folder, faults, programs, jobs):
    """Build the guarded variant for every shard, or take the one that another shard built."""
    answer = folder / "guarded.json"
    if not answer.is_file():
        shutil.rmtree(folder / "guarded", ignore_errors=True)
        variant, unguarded = guarded_variant(build, folder / "guarded", faults, programs, jobs)
        draft = answer.with_suffix(".draft")
        draft.write_text(json.dumps([str(variant.out) if variant else "", unguarded]), encoding="utf-8")
        draft.rename(answer)
    return json.loads(answer.read_text(encoding="utf-8"))


def build_faults(build, folder, run, faults, mine, jobs, record):
    """Build this shard's faults. Return the copy of the build for each, and whether a guard holds the fault."""
    names = sorted({test for fault in faults for test in fault.tests})
    build.require_tests(names)
    build.require_current()
    guarded = [fault for fault in faults if not wants_own_build(fault)]
    place, unguarded = build_guarded(build, folder, guarded, build.programs(names), jobs)
    behind_guard = {fault.name for fault in guarded} - set(unguarded)
    built = {fault.name: (place, True) for fault in mine if fault.name in behind_guard}

    alone = [fault for fault in mine if fault.name not in behind_guard]
    if alone:
        clean = Variant(build, run / "own" / CONTROL)
        clean.folder.mkdir(parents=True)
        if failures := clean.compile({fault.source: fault.text() for fault in alone}, jobs):
            raise ControlFailure(f"the sources do not build without a fault. {first_error(failures[0][1])}")
        clean.link(build.programs({test for fault in alone for test in fault.tests}))
        built[CONTROL] = (str(clean.out), False)
    for fault in alone:
        variant = Variant(build, run / "own" / fault.name)
        variant.folder.mkdir(parents=True)
        if failures := variant.compile({fault.source: fault.broken_text()}, jobs):
            record.add(fault.name, "not built", first_error(failures[0][1]))
        elif variant.has_the_code_of(clean):
            record.add(fault.name, "same code", "the compiler gave what it gives without the fault")
        else:
            variant.link(build.programs(fault.tests))
            built[fault.name] = (str(variant.out), False)
    # A change to the tree or to the dev build during the build would mix two states.
    build.require_current()
    return built


@dataclass(frozen=True)
class TestRun:
    ending: str
    detail: str
    seconds: float
    output: str
    marks: frozenset


def run_test(build, place, name, fault, scratch, limit):
    """Run a CTest case in a copy of the variant's build, which it may write to."""
    copy, temporary = scratch / "build", scratch / "tmp"
    clone(place, copy)
    temporary.mkdir()
    folder = build.working_folder(name)
    if folder.is_relative_to(build.folder):
        folder = copy / folder.relative_to(build.folder)
    else:
        clone(folder, scratch / "folder")
        folder = scratch / "folder"
    marks = {mark: scratch / mark for mark in MARKS}
    environment = {**os.environ, "TMPDIR": str(temporary), "KHAOZ_NATIVE_BREAK": fault,
                   **{f"KHAOZ_NATIVE_BREAK_{mark}": str(path) for mark, path in marks.items()}}
    environment.update(build.moved(row, copy).split("=", 1) for row in build.properties(name).get("ENVIRONMENT", []))
    command = [build.moved(word, copy) for word in build.tests[name]["command"]]
    if fault != CONTROL and any(word.startswith("--khaoz-expect-cases=") for word in command):
        command.append("--abort-after=1")
    started = time.monotonic()
    status, output = run_limited(command, limit, cwd=folder, env=environment)
    seconds = time.monotonic() - started
    return TestRun(*ending_of(status, limit), seconds, output,
                   frozenset(mark for mark, path in marks.items() if path.exists()))


def ending_beside(run, control):
    """Return how the run ended. A failure without what the control left behind is not the test's own."""
    if run.ending == "failure":
        if "ENDED" in control.marks and "LOADED" in run.marks and "ENDED" not in run.marks:
            return "crash"
        if DOCTEST_RESULT in control.output and DOCTEST_RESULT not in run.output:
            return "lost"
    return run.ending


def run_faults(build, run, mine, built, jobs, record):
    ready = [fault for fault in mine if fault.name in built]

    def attempt(place, test, name, limit=CONTROL_LIMIT):
        with tempfile.TemporaryDirectory(dir=run) as scratch:
            return run_test(build, place, test, name, Path(scratch), limit)

    def clean_place(fault):
        place, guarded = built[fault.name]
        return place if guarded else built[CONTROL][0]

    controls = {}
    keys = sorted({(clean_place(fault), test) for fault in ready for test in fault.tests})
    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for key, result in zip(keys, pool.map(lambda key: attempt(*key, CONTROL), keys)):
            if result.ending != "passed":
                raise ControlFailure(f"{key[1]} fails without a fault, {result.detail}\n{last_lines(result.output)}")
            controls[key] = result
    if ready:
        record.add(f"{CONTROL} C++", "passed", f"{len({test for _, test in keys})} CTest cases without a fault")

    def judge(fault):
        place, guarded = built[fault.name]
        doubts, touched = [], False
        for test in fault.tests:
            control = controls[clean_place(fault), test]
            limit = float(build.properties(test).get("TIMEOUT", limit_for(control.seconds)))
            result = attempt(place, test, fault.name, limit)
            touches = ("REACHED" if guarded else "LOADED") in result.marks
            touched |= touches
            ending = ending_beside(result, control)
            if ending == "passed":
                continue
            if touches and ending in ("failure", fault.expect):
                return "caught", f"{test}, {result.detail}"
            doubts.append(f"{test}, {ending}, {result.detail}" + ("" if touches else ", before it reached the fault"))
        if doubts:
            return "unclear", doubts[0]
        return "survived" if touched else "not reached", ", ".join(fault.tests)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for fault, answer in zip(ready, pool.map(judge, ready)):
            record.add(fault.name, *answer)
