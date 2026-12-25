"""Build C++ sources with deliberate faults beside a dev build that is only read, and run its CTest cases on them."""

from concurrent.futures import ThreadPoolExecutor
from importlib import import_module
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time

import native_break_guards as guards
from native_break_faults import CONTROL, ROOT, ControlFailure
from native_break_runs import CONTROL_LIMIT, clone, first_error, last_lines, limit_for, run_limited

sys.path.insert(0, str(ROOT / "native/scripts"))
dev_sources = import_module("check-native-dev-sources")
include_guard = dev_sources.include_guard

DEV_BUILD = dev_sources.DEV_BUILD
GUARDED_SUFFIXES = {".cpp", ".h", ".hpp"}


def wants_own_build(fault):
    return fault.own_build or fault.source.suffix not in GUARDED_SUFFIXES or not guards.guardable(fault, fault.text())


class DevBuild:
    """The parts of a dev build that a variant takes over. Nothing here writes to its folder."""

    def __init__(self, folder):
        self.folder = folder.resolve()
        self.entries = {}
        for entry in dev_sources.read_compile_commands((self.folder / "compile_commands.json").read_bytes()):
            self.entries[dev_sources.object_path(entry, Path(entry["directory"]))] = entry
        # CTest writes a log folder even for a list, so it starts from a folder that only refers to the build.
        with tempfile.TemporaryDirectory() as start:
            (Path(start) / "CTestTestfile.cmake").write_text(f"subdirs({json.dumps(str(self.folder))})\n")
            listing = subprocess.run(["ctest", "--test-dir", start, "--show-only=json-v1"],
                                     check=True, capture_output=True, text=True).stdout
        self.tests = {test["name"]: test for test in json.loads(listing)["tests"] if "command" in test}
        self.links = {}
        for entry in json.loads(dev_sources.ninja_tool(self.folder, "compdb")):
            if entry["command"].startswith(": && ") and (output := self.folder / entry["output"]) not in self.entries:
                self.links[output] = entry["command"]

    def require_tests(self, names):
        if missing := sorted(set(names) - set(self.tests)):
            raise ValueError(f"no such CTest case in {self.folder}: {', '.join(missing)}")
        for name in names:
            if any(row["name"] == "WILL_FAIL" and row["value"] for row in self.tests[name].get("properties", [])):
                raise ValueError(f"{name} is expected to fail, so it cannot show a fault")

    def programs(self, names):
        """Return the built files that the tests start or name in their arguments and environment."""
        used = set()
        for name in names:
            test = self.tests[name]
            words = [*test["command"], *(value.partition("=")[2] for row in test.get("properties", [])
                                         if row["name"] == "ENVIRONMENT" for value in row["value"])]
            used.update(path for word in words if (path := Path(word)) in self.links)
        return used

    def require_current(self, names):
        targets = [path.relative_to(self.folder) for path in self.programs(names)]
        if work := dev_sources.unfinished_work(self.folder, targets):
            raise ValueError(f"{work}\n{self.folder} is not up to date with the tree. Finish a dev build first")


class Variant:
    """One set of changed sources, the objects that read them and the programs that link those objects."""

    def __init__(self, build, folder):
        self.build = build
        self.folder = folder
        self.replaced = {}

    def output(self, path):
        return self.folder / "out" / path.relative_to(self.build.folder)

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
        read = dev_sources.included_headers(self.build.folder, set(sources))
        affected = [path for path in self.build.entries if read.get(path)]
        unread = set(sources) - {source for path in affected for source in read[path]}
        if unread:
            raise ValueError(f"no object of {self.build.folder} reads {', '.join(map(str, sorted(unread)))}")

        def run(path):
            entry = self.build.entries[path]
            output = self.output(path)
            output.parent.mkdir(parents=True, exist_ok=True)
            options = include_guard.own_options(entry)
            command = [include_guard.compile_arguments(entry, windows=False)[0], "-ivfsoverlay", str(overlay), *options,
                       "-w", "-ferror-limit=0", "-c", "-o", str(output), entry["file"]]
            return subprocess.run(command, cwd=entry["directory"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                  text=True)

        with ThreadPoolExecutor(max_workers=jobs) as pool:
            results = list(zip(affected, pool.map(run, affected)))
        self.replaced = {path: self.output(path) for path in affected}
        return [(read[path], result.stdout) for path, result in results if result.returncode != 0]

    def link(self, programs):
        for path in sorted(programs):
            self.link_one(path)

    def link_one(self, path):
        """Link the output again if it takes a replaced file, and return whether it does."""
        if path in self.replaced or path not in self.build.links:
            return path in self.replaced
        words = self.build.links[path].split()
        parts = {word: (self.build.folder / word).resolve() for word in words if not word.startswith("-")}
        changed = {word: part for word, part in parts.items() if part != path and self.link_one(part)}
        if not changed:
            return False
        output = self.output(path)
        output.parent.mkdir(parents=True, exist_ok=True)
        names = {word: str(self.replaced[part]) for word, part in changed.items()}
        names.update({word: str(output) for word, part in parts.items() if part == path})
        command = re.sub(r"(?<!\S)\S+", lambda match: names.get(match[0], match[0]), self.build.links[path])
        # The loader searches the folders in this order, so a changed library is found before the one of the dev build.
        command = command.replace(f"-o {output}", f"-o {output} -Wl,-rpath,{output.parent}")
        subprocess.run(command, shell=True, cwd=self.build.folder, check=True, capture_output=True, text=True)
        self.replaced[path] = output
        return True

    def state(self):
        return {str(path): str(output) for path, output in self.replaced.items()}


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


def run_test(test, replaced, scratch, fault, limit):
    """Run a CTest case with its files replaced. Return whether it passed, how it ended, its seconds and its output."""
    def current(word):
        name, separator, value = word.partition("=")
        return replaced.get(word) or name + separator + replaced.get(value, value)

    properties = {row["name"]: row["value"] for row in test.get("properties", [])}
    environment = {**os.environ, "KHAOZ_NATIVE_BREAK": fault, "KHAOZ_NATIVE_BREAK_REACHED": str(scratch / "reached")}
    for row in properties.get("ENVIRONMENT", []):
        name, _, value = current(row).partition("=")
        environment[name] = value
    command = [current(word) for word in test["command"]]
    if fault != CONTROL and any(word.startswith("--khaoz-expect-cases=") for word in command):
        command.append("--abort-after=1")
    # Some tests write into their folder, which is a part of the dev build, and several run at a time.
    folder = scratch / "folder"
    clone(properties["WORKING_DIRECTORY"], folder)
    started = time.monotonic()
    status, output = run_limited(command, limit, cwd=folder, env=environment)
    if status is None:
        ending = f"no end in {limit:.0f} s"
    else:
        ending = signal.Signals(-status).name if status < 0 else f"exit {status}"
    return status == 0, ending, time.monotonic() - started, output


def build_guarded(build, folder, faults, programs, jobs):
    """Build the guarded variant for every shard, or take the one that another shard built."""
    answer = folder / "guarded.json"
    if not answer.is_file():
        shutil.rmtree(folder / "guarded", ignore_errors=True)
        variant, unguarded = guarded_variant(build, folder / "guarded", faults, programs, jobs)
        draft = answer.with_suffix(".draft")
        draft.write_text(json.dumps([variant.state() if variant else {}, unguarded]), encoding="utf-8")
        draft.rename(answer)
    return json.loads(answer.read_text(encoding="utf-8"))


def build_faults(build, folder, run, faults, mine, jobs, record):
    """Build this shard's faults. Return the replaced files by fault, and whether a guard holds the fault."""
    names = sorted({test for fault in faults for test in fault.tests})
    build.require_tests(names)
    build.require_current(names)
    guarded = [fault for fault in faults if not wants_own_build(fault)]
    replaced, unguarded = build_guarded(build, folder, guarded, build.programs(names), jobs)
    behind_guard = {fault.name for fault in guarded} - set(unguarded)
    built = {fault.name: (replaced, True) for fault in mine if fault.name in behind_guard}

    alone = [fault for fault in mine if fault.name not in behind_guard]
    versions = [(fault.name, {fault.source: fault.broken_text()}, fault.tests) for fault in alone]
    if alone:
        versions.insert(0, (CONTROL, {fault.source: fault.text() for fault in alone},
                            {test for fault in alone for test in fault.tests}))
    for name, sources, tests in versions:
        variant = Variant(build, run / "own" / name)
        variant.folder.mkdir(parents=True)
        if failures := variant.compile(sources, jobs):
            if name == CONTROL:
                raise ControlFailure(f"the sources do not build without a fault. {first_error(failures[0][1])}")
            record.add(name, "not built", first_error(failures[0][1]))
        else:
            variant.link(build.programs(tests))
            built[name] = (variant.state(), False)
    # A change to the tree or to the dev build during the build would mix two states.
    build.require_current(names)
    return built


def run_faults(build, run, mine, built, jobs, record):
    ready = [fault for fault in mine if fault.name in built]

    def attempt(replaced, test, name, limit=CONTROL_LIMIT):
        with tempfile.TemporaryDirectory(dir=run) as scratch:
            result = run_test(build.tests[test], replaced, Path(scratch), name, limit)
            return *result, (Path(scratch) / "reached").exists()

    def control(key):
        guarded, test = key
        shared = (built[fault.name][0] for fault in ready if built[fault.name][1])
        return attempt(next(shared) if guarded else built[CONTROL][0], test, CONTROL)

    seconds = {}
    keys = sorted({(built[fault.name][1], test) for fault in ready for test in fault.tests})
    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for (_, test), (passed, ending, took, output, _) in zip(keys, pool.map(control, keys)):
            if not passed:
                raise ControlFailure(f"{test} fails without a fault, {ending}\n{last_lines(output)}")
            seconds[test] = max(took, seconds.get(test, 0))
    if ready:
        record.add(f"{CONTROL} C++", "passed", f"{len(seconds)} CTest cases without a fault")

    def judge(fault):
        replaced, guarded = built[fault.name]
        reached_once = False
        for test in fault.tests:
            passed, ending, _, output, reached = attempt(replaced, test, fault.name, limit_for(seconds[test]))
            reached_once |= reached
            if passed:
                continue
            if ending == "SIGKILL":
                return "killed", test
            if guarded and not reached:
                return "failed early", f"{test} did not reach the fault. {last_lines(output, 3)}"
            return "caught", f"{test}, {ending}"
        if guarded and not reached_once:
            return "not reached", ", ".join(fault.tests)
        return "survived", ", ".join(fault.tests)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        for fault, answer in zip(ready, pool.map(judge, ready)):
            record.add(fault.name, *answer)
