#!/usr/bin/env python3
"""Compare the objects that the Windows jobs of one run, and the stored copy, keep under the same keys."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import os
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory
from typing import NamedTuple

from msvc_static_locals import only_reordered
from native_object_cache import cache_files

X64 = b"\x64\x86"
# The class ID of a /bigobj header in https://learn.microsoft.com/windows/win32/debug/pe-format and winnt.h.
BIG_OBJECT = bytes.fromhex("c7a1bad1eebaa94baf20faf66aa4dcb8")
TIME_BYTES = 4
MANY_REORDERED = 0.05
# The record S_OBJNAME of the debug data: its type, a signature and the path of the object.
OBJECT_NAME = re.compile(rb"\x01\x11.{4}([ -~]+\.obj)\0", re.S)


class Comparison(NamedTuple):
    stored: int
    stored_different: int
    jobs: int
    jobs_different: int
    new: int
    reordered: int
    differences: list
    stored_is_foreign: bool


def time_stamp_offset(contents):
    """Where the header keeps the time of the compile, the only bytes that may have another value after another compile."""
    if contents[:2] == X64:
        return 4
    if contents[:4] == b"\0\0\xff\xff" and contents[6:8] == X64 and contents[12:28] == BIG_OBJECT:
        return 8
    raise ValueError("It is no x64 object of MSVC")


def without_time_stamp(contents):
    offset = time_stamp_offset(contents)
    return contents[:offset] + contents[offset + TIME_BYTES:]


def unpack(ccache, entry):
    with TemporaryDirectory() as folder:
        subprocess.run([ccache, "--extract-result", entry], cwd=folder, check=True, capture_output=True, text=True)
        return (Path(folder) / "ccache-result.o").read_bytes()


def read_object(ccache, entry):
    """The digest of a stored object without its time stamp, and the path that the object records for itself."""
    try:
        contents = unpack(ccache, entry)
        compared = without_time_stamp(contents)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        raise ValueError(f"The object of {entry} cannot be read: {error} {getattr(error, 'stderr', '')}".strip()) from error
    name = OBJECT_NAME.search(contents)
    return hashlib.sha256(compared).digest(), name[1].decode().replace("\\", "/") if name else f"{entry.parent.name}{entry.name}.obj"


def entries(folder):
    found = {"".join(path.relative_to(folder).parts): path for path in cache_files(folder)}
    if not found:
        raise ValueError(f"{folder} holds no object of ccache")
    return found


def compare(ccache, build, worlddata, stored=None):
    ccache = Path(ccache).absolute()
    build, worlddata = entries(build.absolute()), entries(worlddata.absolute())
    kept = entries(stored.absolute()) if stored else {}
    in_jobs = build.keys() & worlddata.keys()
    fresh = build.keys() | worlddata.keys()
    in_stored = kept.keys() & fresh
    if not in_jobs and not in_stored:
        raise ValueError("No two stores share a key, so nothing was compared")
    wanted = [store[key] for store in (build, worlddata, kept) for key in store.keys() & (in_jobs | in_stored)]
    with ThreadPoolExecutor(os.cpu_count()) as pool:
        objects = dict(zip(wanted, pool.map(lambda entry: read_object(ccache, entry), wanted)))

    def judged(one, other):
        """The keys whose objects differ, and those whose objects only list their static variables in another order."""
        unequal = {key for key in one.keys() & other.keys() if objects[one[key]][0] != objects[other[key]][0]}
        reordered = {key for key in unequal if only_reordered(unpack(ccache, one[key]), unpack(ccache, other[key]))}
        return unequal - reordered, reordered

    (jobs_different, *moved), *stored_pairs = judged(build, worlddata), judged(build, kept), judged(worlddata, kept)
    stored_different = stored_pairs[0][0] | stored_pairs[1][0]
    different = jobs_different | stored_different
    reordered = set().union(*moved, *(pair[1] for pair in stored_pairs)) - different
    names = {objects[store[key]][1] for store in (build, worlddata, kept) for key in different & store.keys()}
    return Comparison(len(in_stored), len(stored_different), len(in_jobs), len(jobs_different), len(fresh - kept.keys()),
                      len(reordered), sorted(names), bool(kept) and not in_stored)


def warnings(result):
    """What is no difference and still has to be looked at."""
    found = []
    if result.stored_is_foreign:
        found.append("No object of the stored copy was compared, because it shares no key with this run. "
                     "A new option or header of every object does that.")
    if result.reordered > MANY_REORDERED * max(result.stored, result.jobs):
        found.append(f"{result.reordered:,} objects list their static variables in another order, which is more than "
                     f"{MANY_REORDERED:.0%} of the compared ones. Look whether the compiler or the comparison has changed.")
    return found


def report(result):
    lines = ["| Windows objects with the same key | Compared | Different |", "|---|---:|---:|",
             f"| This run and the stored copy | {result.stored:,} | {result.stored_different:,} |",
             f"| The build job and the world data job | {result.jobs:,} | {result.jobs_different:,} |",
             f"| Of all these, equal with their static variables in another order | {result.reordered:,} | 0 |", "",
             f"No stored copy holds {result.new:,} of the keys of this run. They are new, and nothing was compared with them."]
    for warning in warnings(result):
        lines += ["", f"**{warning}**"]
    if result.differences:
        lines += ["", "These objects differ in more than their time stamp and that order:", "", *(f"- `{name}`" for name in result.differences)]
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ccache", type=Path, required=True)
    parser.add_argument("--build", type=Path, required=True, help="The objects of the build job")
    parser.add_argument("--worlddata", type=Path, required=True, help="The objects of the world data job")
    parser.add_argument("--stored", type=Path, help="The objects that an earlier run stored")
    args = parser.parse_args()
    try:
        result = compare(args.ccache, args.build, args.worlddata, args.stored)
    except (OSError, ValueError) as error:
        print(f"The Windows objects could not be compared: {error}", file=sys.stderr)
        return 2
    text = report(result)
    print(text)
    for warning in warnings(result):
        print(f"::warning::{warning}")
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(summary, "a", encoding="utf-8") as stream:
            print("", text, "", sep="\n", file=stream)
    return int(bool(result.differences))


if __name__ == "__main__":
    sys.exit(main())
