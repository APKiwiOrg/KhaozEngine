#!/usr/bin/env python3
"""Keep one copy of each cache on main. A copy goes only when GitHub lists a newer one."""

import argparse
from datetime import datetime
import json
import os
import re
import subprocess
import sys
import time

from native_object_policy import CACHE_KINDS

MAIN_REF = "refs/heads/main"
CACHE_LIST = f"actions/caches?ref={MAIN_REF}&sort=created_at&direction=desc&per_page=100"
LISTING_TRIES = 6
LISTING_WAIT_SECONDS = 10


def gh(*args):
    return subprocess.run(["gh", *args], check=True, stdout=subprocess.PIPE, text=True).stdout


def repository():
    return os.environ["GITHUB_REPOSITORY"]


def api(path, *options):
    text = gh("api", *options, f"repos/{repository()}/{path}")
    return json.loads(text) if text.strip() else None


def cached_entries():
    """The copies on main, or nothing when the pages of the listing disagree."""
    pages = api(CACHE_LIST, "--paginate", "--slurp")
    entries = [entry for page in pages for entry in page["actions_caches"]]
    ids = {entry["id"] for entry in entries}
    if ({page["total_count"] for page in pages} != {len(entries)} or len(ids) != len(entries)
            or any(type(identifier) is not int or identifier < 1 for identifier in ids)):
        return None
    return [entry for entry in entries if entry["ref"] == MAIN_REF]


def copies(entries, prefix, suffix):
    """When each copy with this name was saved and its number, newest first."""
    key = re.compile(re.escape(prefix) + suffix)
    return sorted(((datetime.fromisoformat(entry["created_at"]), entry["id"])
                   for entry in entries if key.fullmatch(entry["key"])), reverse=True)


def replaced_copies(entries, kind):
    current = copies(entries, kind.prefix, kind.suffix)
    replaced = current[1:]
    for prefix in kind.old_prefixes:
        # Nothing can take the place of a copy under an old name until one under the new name is there.
        replaced += copies(entries, prefix, kind.suffix)[0 if current else 1:]
    return [identifier for _, identifier in replaced]


def copies_until(entries, kind, ended):
    """Every copy of this kind that was saved by this time, under any of its names."""
    cutoff = datetime.fromisoformat(ended)
    return [identifier for prefix in (kind.prefix, *kind.old_prefixes)
            for created, identifier in copies(entries, prefix, kind.suffix) if created <= cutoff]


def delete_cache(identifier):
    command = ["gh", "api", "--include", "-X", "DELETE", f"repos/{repository()}/actions/caches/{identifier}"]
    result = subprocess.run(command, capture_output=True, text=True)
    if result.returncode:
        status = re.match(r"HTTP/\S+ ([0-9]{3})(?:\s|$)", result.stdout)
        if status is None:
            raise ValueError(f"gh exited with code {result.returncode}")
        if status[1] != "404":
            raise ValueError(f"GitHub returned HTTP {status[1]}")


def listing_with(key):
    """The listing once it holds this key, which GitHub can show some time after the save."""
    for attempt in range(LISTING_TRIES):
        if attempt:
            time.sleep(LISTING_WAIT_SECONDS)
        try:
            entries = cached_entries()
        except (subprocess.CalledProcessError, json.JSONDecodeError) as error:
            print(f"native_cache_copies: {error}", file=sys.stderr)
            continue
        if any(entry["key"] == key for entry in entries or ()):
            return entries
    raise ValueError(f"GitHub lists no copy {key}, so nothing was deleted")


def main():
    parser = argparse.ArgumentParser(description="Delete what a copy has replaced, once GitHub lists that copy.")
    parser.add_argument("key", help="The key that this job has just saved")
    key = parser.parse_args().key
    try:
        kind = next((kind for kind in CACHE_KINDS if re.fullmatch(re.escape(kind.prefix) + kind.suffix, key)), None)
        if kind is None:
            raise ValueError(f"{key} is not the name of a copy that main keeps")
        for identifier in replaced_copies(listing_with(key), kind):
            delete_cache(identifier)
    except (OSError, ValueError, TypeError, KeyError) as error:
        print(f"native_cache_copies: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
