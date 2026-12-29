#!/usr/bin/env python3
"""Run clang-tidy over the first-party sources, or skip one whose every input already gave a clean run."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from functools import lru_cache
import hashlib
from importlib import import_module
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

from compile_commands import compile_arguments, read_compile_commands

include_guard = import_module("check-vendored-includes")
NATIVE = Path(__file__).resolve().parents[1]


@lru_cache(maxsize=None)
def content_digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def dependency_paths(rule):
    """The files of one make rule, as Clang writes them."""
    _, separator, names = rule.replace("\\\n", " ").partition(": ")
    if not separator:
        raise ValueError("the compiler wrote no dependency rule")
    return [re.sub(r"\\([ #])", r"\1", name).replace("$$", "$") for name in re.findall(r"(?:\\.|[^\s\\])+", names)]


def files_read(entry, build):
    directory = (build / entry["directory"]).resolve()
    with tempfile.TemporaryDirectory(prefix="khaoz-tidy-reads-") as scratch:
        rule = Path(scratch) / "reads.d"
        # The guard's command ends in: -E -o OUTPUT SOURCE.
        command = include_guard.preprocess_command(entry, rule)
        subprocess.run([*command[:-4], "-M", "-MF", str(rule), command[-1]], cwd=directory, check=True)
        paths = dependency_paths(rule.read_text(encoding="utf-8"))
    source = (directory / entry["file"]).resolve()
    resolved = {(directory / path).resolve() for path in paths}
    if source not in resolved:
        raise ValueError("the compiler left the source out of its dependency rule")
    return resolved


def verdict_key(entries, build, shared):
    """Everything a clang-tidy run of one source depends on. The linter's own headers follow from its version."""
    reads = set().union(*(files_read(entry, build) for entry in entries))
    commands = sorted([entry["directory"], compile_arguments(entry, windows=False)] for entry in entries)
    facts = [shared, commands, sorted((str(path), content_digest(str(path))) for path in reads)]
    return hashlib.sha256(json.dumps(facts).encode()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("-p", required=True, type=Path, metavar="BUILD_DIR")
    parser.add_argument("--config-file", required=True, type=Path)
    parser.add_argument("--verdicts", required=True, type=Path, help="Keys of clean runs, read first and then replaced")
    parser.add_argument("--clang-tidy", default="clang-tidy")
    parser.add_argument("--jobs", type=int, default=4)
    args = parser.parse_args()
    build = args.p.resolve()
    vendor = NATIVE / "third_party"

    subject = build / "compile_commands.json"
    try:
        entries = read_compile_commands(subject.read_bytes())
        sources = sorted({source for _, _, source in include_guard.first_party_entries(entries, build, vendor)})
        if not sources:
            raise ValueError("compilation database contains no first-party translation units")
        commands = {source: [] for source in sources}
        for entry in entries:
            source = (build / entry["directory"] / entry["file"]).resolve()
            if source in commands:
                commands[source].append(entry)
        version = subprocess.run([args.clang_tidy, "--version"], capture_output=True, text=True, check=True).stdout
        shared = [version, content_digest(str(args.config_file)), content_digest(__file__)]
        known = set(args.verdicts.read_text(encoding="ascii").split()) if args.verdicts.exists() else set()
    except (OSError, KeyError, TypeError, ValueError, subprocess.CalledProcessError) as error:
        print(f"{subject}: {error}", file=sys.stderr)
        return 1

    def lint(source):
        key = verdict_key(commands[source], build, shared)
        if key in known:
            return key, None
        return key, subprocess.run([args.clang_tidy, "-quiet", "-p", str(build), f"--config-file={args.config_file}",
                                    str(source)], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

    clean, checked, failed = set(), 0, 0
    with ThreadPoolExecutor(args.jobs) as workers:
        for source, pending in [(source, workers.submit(lint, source)) for source in sources]:
            try:
                key, result = pending.result()
            except (OSError, KeyError, TypeError, ValueError, subprocess.CalledProcessError) as error:
                print(f"{source}: {error}", file=sys.stderr)
                failed += 1
                continue
            checked += result is not None
            if result is not None and result.returncode != 0:
                print(f"{source}:\n{result.stdout}", file=sys.stderr)
                failed += 1
            else:
                clean.add(key)
    args.verdicts.parent.mkdir(parents=True, exist_ok=True)
    args.verdicts.write_text("".join(key + "\n" for key in sorted(clean)), encoding="ascii")
    print(f"clang-tidy: {len(sources)} sources, {checked} checked, {failed} failed")
    return int(failed > 0)


if __name__ == "__main__":
    sys.exit(main())
