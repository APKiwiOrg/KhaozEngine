"""A precompiled header for the local lint, made by the clang that lies beside clang-tidy."""

import fcntl
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

HEADER = Path(__file__).resolve().parents[1] / "cmake/precompiled/standard.hpp"
# check-native-dev-sources.py writes the local database into a folder of this name. Hosted lint reads another one.
LOCAL = "lint"
FEWEST = 8
# Clang reads these options at each use, so a header parsed without them fits as well.
NEUTRAL = {"-ffp-contract=off", "-fno-fast-math"}


def header_arguments(arguments, clang_tidy):
    """Return the options that give clang-tidy a header for its one source, or none where it has no use."""
    sources = [word for word in arguments if word.endswith(".cpp")]
    clang = Path(shutil.which(clang_tidy) or clang_tidy).resolve().with_name("clang")
    if "-p" not in arguments or len(sources) != 1 or not os.access(clang, os.X_OK):
        return []
    folder = Path(arguments[arguments.index("-p") + 1]).resolve()
    if folder.name != LOCAL:
        return []
    entries = {entry["file"]: entry for entry in json.loads((folder / "compile_commands.json").read_text(encoding="utf-8"))}
    entry = entries.get(os.path.abspath(sources[0])) or entries.get(os.path.realpath(sources[0]))
    if entry is None or "arguments" not in entry:
        return []
    shared = _options(entry)
    if sum(name.endswith(".cpp") and "arguments" in other and _options(other) == shared for name, other in entries.items()) < FEWEST:
        return []
    header = _make(folder, shared, clang)
    return [f"--extra-arg={word}" for word in ("-include-pch", header)] if header else []


def _options(entry):
    """The options of a source that decide how the standard library parses."""
    words, options = iter(entry["arguments"][1:]), []
    for word in words:
        if word in ("-o", "-isystem"):
            next(words)
        elif word not in NEUTRAL and word not in ("-c", entry["file"]) and not word.startswith("-I"):
            options.append(word)
    return options


def _make(folder, options, clang):
    """Return the header for these options and this clang, and make it when it is not there yet."""
    group, library = _digest([str(clang), options]), []
    # clang refuses a header when one of its files has another time than it had then, even with the same contents.
    made_from = [str(HEADER), HEADER.read_text(encoding="utf-8"), _state(HEADER), _state(clang)]
    if "-isysroot" in options:
        sdk = Path(options[options.index("-isysroot") + 1])
        # clang prefers the C++ library beside it, and clang-tidy reads the one of the SDK.
        library = ["-stdlib++-isystem", str(sdk / "usr/include/c++/v1")]
        made_from += [library, _state(sdk / "SDKSettings.json")]
    header = folder / f"{group}-{_digest(made_from)}.pch"
    with open(folder / f"{group}.lock", "w", encoding="utf-8") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        if header.exists():
            return header
        draft = folder / f"{group}.draft"
        result = subprocess.run([clang, *options, *library, "-x", "c++-header", HEADER, "-o", draft], cwd=folder, capture_output=True, text=True)
        if result.returncode != 0:
            print(f"This lint runs without a precompiled header. {result.stderr.strip()}", file=sys.stderr)
            return None
        for old in folder.glob(f"{group}-*.pch"):
            old.unlink()
        os.replace(draft, header)
    return header


def _state(path):
    """What changes when another file takes the place of this one under the same path."""
    state = path.stat()
    return [state.st_mtime_ns, state.st_size]


def _digest(value):
    return hashlib.sha256(json.dumps(value).encode()).hexdigest()[:12]
