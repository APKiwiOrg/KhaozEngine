#!/usr/bin/env python3
"""Plant what only an MSVC object records, and refuse a cache or a comparison that does not see it."""

import argparse
from importlib import import_module
import json
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import time
from typing import NamedTuple
from unittest import mock

from native_object_cache import TARGET_NAMESPACE, QualifiedObjectCache, log_statistics
from native_source import NATIVE

STORES = import_module("compare-object-stores")
tools_digest = import_module("msvc-tools-digest").tools_digest
# An object records the checksum of a header only when a line of code comes from it.
HEADER = "inline int header_value(int value) { return value + 1; }  // first\n"
# With the library of the compiler, the check also reads the line markers of its headers.
SYSTEM_HEADER = "#include <vector>\n" if os.name == "nt" else ""
WITHOUT_FILES = """import runpy, sys
main = runpy.run_path(sys.argv[1])["main"]
main.__globals__["file_digests"] = lambda text: []
sys.exit(main(sys.argv[2:]))
"""


class Case(NamedTuple):
    name: str
    header: str = HEADER
    options: tuple = ()
    target: str = "first"
    include: str = ""


UNCHANGED = Case("Nothing")
CHANGED_HEADER = Case("A comment in a header", header=HEADER.replace("first", "other"))
CASES = (CHANGED_HEADER,
         Case("An unused definition", options=("-DUNUSED",)),
         Case("The path of the object and of its /Fd file", target="second"),
         Case("An unused folder in INCLUDE", include="unused"))
OTHER_TARGET = Case("A large object of another target", options=("/bigobj",), target="second")


class Row(NamedTuple):
    case: str
    passed: bool
    qualified: str
    plain: str


class Finding(NamedTuple):
    check: str
    passed: bool
    result: str


class Side:
    """One source and one store, with the settings of the build or with some of them taken out."""

    def __init__(self, folder, store, ccache, *, adjust=None, namespace=True):
        self.folder, self.namespace = folder, namespace
        folder.mkdir(exist_ok=True)
        (folder / "unit.cpp").write_text(f'{SYSTEM_HEADER}#include "value.h"\nint value(int start) {{ return header_value(start); }}\n')
        self.environments = {}
        for include in ("", *(case.include for case in CASES if case.include)):
            folders = ";".join(filter(None, (os.environ.get("INCLUDE"), include and str(folder / include))))
            with mock.patch.dict(os.environ, INCLUDE=folders):
                cache = QualifiedObjectCache(folder, NATIVE, "win-x64", store, ccache=ccache, compile_all=False)
            self.environments[include] = adjust(cache.environment) if adjust else cache.environment
        self.launcher, self.compiler = cache.launcher, cache.msvc.compiler

    def compile(self, case, *launcher):
        (self.folder / "value.h").write_text(case.header)
        target = Path("CMakeFiles") / f"{case.target}.dir"
        (self.folder / target).mkdir(parents=True, exist_ok=True)
        output = target / "unit.cpp.obj"
        subprocess.run([*launcher, self.compiler, "/nologo", "/TP", *case.options, "/O2", "/Z7", "/showIncludes",
                        f"/Fo{output}", f"/Fd{target}{os.sep}", "/FS", "-c", self.folder / "unit.cpp"],
                       cwd=self.folder, env=self.environments[case.include], check=True, stdout=subprocess.PIPE,
                       stderr=subprocess.STDOUT)
        return (self.folder / output).read_bytes()

    def cached(self, case):
        """Whether ccache reused an object for this case, and the object."""
        names = []
        if self.namespace:
            names.append(TARGET_NAMESPACE.replace("$<TARGET_PROPERTY:BINARY_DIR>", self.folder.as_posix())
                         .replace("$<TARGET_PROPERTY:NAME>", case.target))
        before = self.hits()
        contents = self.compile(case, self.launcher, *names)
        return self.hits() > before, contents

    def hits(self):
        return int(log_statistics(self.launcher, self.environments[""])["preprocessed_cache_hit"])


def qualified_answer(side, case):
    first, second = (side.cached(case)[0] for _ in range(2))
    if first:
        return False, "**wrong hit**"
    return second, "compiled, then reused" if second else "**never reused**"


def plain_answer(side, case):
    hit, contents = side.cached(case)
    if not hit:
        return "no hit"
    fresh = STORES.without_time_stamp(side.compile(case))
    return "wrong hit" if STORES.without_time_stamp(contents) != fresh else "hit with the right object"


def check_cache(folder, ccache):
    def ccache_alone(environment):
        plain = {key: value for key, value in environment.items() if key not in ("CCACHE_PREFIX_CPP", "CCACHE_EXTRAFILES")}
        return {**plain, "CCACHE_COMPILERCHECK": "content"}

    qualified = Side(folder / "build", folder / "objects", ccache)
    control = Side(folder / "plain", folder / "plain-objects", ccache, adjust=ccache_alone, namespace=False)
    control.cached(UNCHANGED)
    return [Row(case.name, *qualified_answer(qualified, case), plain_answer(control, case)) for case in (UNCHANGED, *CASES)]


def check_time_stamp(side, case):
    """cl writes the seconds of its own run, so they show that the comparison leaves out the right four bytes."""
    before = int(time.time())
    contents = side.compile(case)
    offset = STORES.time_stamp_offset(contents)
    passed = before <= int.from_bytes(contents[offset:offset + STORES.TIME_BYTES], "little") <= time.time()
    return Finding(f"The time in {case.name[0].lower()}{case.name[1:]}", passed, f"at byte {offset}" if passed else f"**not at byte {offset}**")


def check_comparison(folder, ccache):
    """Fill two stores with a changed comment between them, with the wrapper of the build and without its checksum of the files."""
    (folder / "without_files.py").write_text(WITHOUT_FILES)

    def without_files(environment):
        command, wrapper = environment["CCACHE_PREFIX_CPP"].rsplit(" ", 1)
        return {**environment, "CCACHE_PREFIX_CPP": f"{command} {folder / 'without_files.py'} {wrapper}"}

    found = []
    for name, adjust in (("real", None), ("blind", without_files)):
        stores = [folder / f"{name}-{number}" for number in range(2)]
        for store, case in zip(stores, (UNCHANGED, CHANGED_HEADER)):
            side = Side(folder / name, store, ccache, adjust=adjust)
            side.cached(OTHER_TARGET)
            side.cached(case)
        found.append(STORES.compare(ccache, *stores))
    real, blind = found
    equal = (real.jobs, real.differences) == (1, [])
    seen = (blind.jobs, blind.jobs_different) == (2, 1) and "first.dir/unit.cpp.obj" in blind.differences[0]
    return [Finding("Two stores that hold one object twice", equal, "equal" if equal else f"**{real}**"),
            Finding("Two stores with one old object", seen, "found" if seen else f"**not found: {blind}**"),
            *(check_time_stamp(side, case) for case in (UNCHANGED._replace(name="An ordinary object"), OTHER_TARGET))]


def summarize(text):
    print(text)
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(summary, "a", encoding="utf-8") as stream:
            print("", text, "", sep="\n", file=stream)


def warn(text):
    print("::warning::" + text.partition("\n")[0])
    summarize(text)


def plant(ccache):
    """The names of the cases that were not seen."""
    # The compiler can leave a server behind that still works in this folder.
    with TemporaryDirectory(ignore_cleanup_errors=True) as temporary:
        folder = Path(temporary).resolve()
        rows, findings = check_cache(folder, ccache), check_comparison(folder, ccache)
    summarize("\n".join(["| What changed | ccache as the build uses it | ccache alone |", "|---|---|---|",
                         *(f"| {row.case} | {row.qualified} | {row.plain} |" for row in rows),
                         "", "| The comparison of stores | Result |", "|---|---|",
                         *(f"| {finding.check} | {finding.result} |" for finding in findings)]))
    return [item[0] for item in (*rows, *findings) if not item.passed]


def fill_record(ccache):
    """What the byte check has to know: the tools, or none that can use ccache, and what the planted cases showed."""
    record = {"tools": "", "failed": [], "error": ""}
    try:
        record["tools"] = tools_digest(ccache)
    except Exception as error:  # Any doubt about the tools compiles everything.
        warn(f"Windows compiles everything without ccache. {type(error).__name__}: {error}")
        return record
    try:
        record["failed"] = plant(Path(ccache))
    except Exception as error:  # Nothing may be stored that nobody checked.
        output = (getattr(error, "output", None) or b"").decode(errors="replace")
        record["error"] = f"{type(error).__name__}: {error}"
        warn(f"The planted cases could not run, so nothing is stored. {record['error']}\n{output}")
    return record


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ccache", required=True)
    parser.add_argument("--record", type=Path, required=True, help="Where the byte check of the run finds the result")
    args = parser.parse_args()
    record = fill_record(args.ccache)
    args.record.write_text(json.dumps(record) + "\n", encoding="utf-8")
    if record["failed"]:
        warn(f"The object cache fails for {', '.join(record['failed'])}, so nothing is stored.")
    return int(not record["tools"] or bool(record["failed"] or record["error"]))


if __name__ == "__main__":
    sys.exit(main())
