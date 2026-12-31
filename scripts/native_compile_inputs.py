"""Compare two trees of native/ by the files that a compiler or a build script reads."""

from functools import lru_cache
import hashlib
import json
import os
import re
import subprocess

from native_source import git_command


def unread(path):
    return path.endswith(".md") or path.startswith("scripts/test_")


def listed_here(tree, native):
    # Without this setting a clone without blobs asks its origin for an unknown tree.
    listing = subprocess.run([*git_command(native), "ls-tree", "-rz", tree], capture_output=True,
                             env={**os.environ, "GIT_NO_LAZY_FETCH": "1"})
    if listing.returncode:
        return None
    entries = []
    for entry in listing.stdout.split(b"\0")[:-1]:
        metadata, path = entry.split(b"\t", 1)
        entries.append((os.fsdecode(path), *metadata.decode("ascii").split()))
    return entries


def listed_by_github(tree, github_object):
    listing = github_object(f"git/trees/{tree}?recursive=1")
    if listing["sha"] != tree or listing["truncated"] is not False:
        raise ValueError(f"GitHub did not list the whole tree {tree}")
    return [(entry["path"], entry["mode"], entry["type"], entry["sha"])
            for entry in listing["tree"] if entry["type"] != "tree"]


@lru_cache(maxsize=None)
def compile_inputs(tree, native, github_object):
    """The digest of what a build reads from a native tree, or None where the tree cannot be listed whole."""
    if not isinstance(tree, str) or not re.fullmatch(r"[0-9a-f]{40}", tree):
        return None
    try:
        entries = listed_here(tree, native)
        if entries is None:
            entries = listed_by_github(tree, github_object)
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError):
        return None
    read = sorted(entry for entry in entries if not unread(entry[0]))
    return hashlib.sha256(json.dumps(read).encode()).hexdigest() if read else None


def same_compile_inputs(tree, own, native, github_object):
    expected = compile_inputs(own, native, github_object)
    return expected is not None and compile_inputs(tree, native, github_object) == expected
