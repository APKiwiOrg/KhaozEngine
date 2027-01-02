"""Names and rules that Product CI and the workflow on main share about the native object caches."""

import re
from typing import NamedTuple

# Every platform has an object cache, and only these events compile from it.
LINUX_RIDS = ("linux-x64", "linux-arm64")
MAC_RID = "osx-arm64"
WINDOWS_RID = "win-x64"
REUSE_EVENTS = ("pull_request", "merge_group")
# A library run compares what it built from nothing with what the landing tested. Windows compares its objects with the
# stored ones instead, since the library of cl holds its time and a new debug ID.
LANDING_RIDS = (*LINUX_RIDS, MAC_RID)
COMPARED_RIDS = (*LANDING_RIDS, WINDOWS_RID)
TAKEOVER_RIDS = (MAC_RID,)
# A library run hands over the objects of these platforms, and maintenance saves them as one copy each.
STORED_RIDS = (*LINUX_RIDS, WINDOWS_RID)
STORE_JOBS = ("build", "worlddata")
SAVED_STATUSES = ("equal", "no-partner")
# What each Windows job of a library run says about its fill, beside its test results.
FILL_RECORD = "object-fill.json"
SANITIZER_CACHE_PREFIX = "native-sanitizer-objects-v1-"
SHADER_CACHE_PREFIXES = tuple(f"shader-stages-v1-{platform}-"
                              for platform in ("Linux-X64", "Linux-ARM64", "macOS-ARM64", "Windows-X64"))
# Each change of their inputs stores one more complete copy. No other kind of download is ever trimmed.
# Main fills each NuGet copy from nothing, so it holds what one restore needs and does not grow.
NUGET_CACHE_PREFIX = "nuget-Windows-v2-"
DOWNLOAD_CACHE_PREFIXES = (NUGET_CACHE_PREFIX, *(f"native-build-tool-archives-{rid}-" for rid in LANDING_RIDS))

SWITCH_LABEL = "native-object-cache-off"
FINDING = "native-object-compare"
RUN_TITLE = "Product CI native library"
CARRY_TITLE = RUN_TITLE + " carry"
CLEAN_TITLE = RUN_TITLE + " clean"
COMPARE_JOB = "Test: native-object-bytes-"
EQUAL_STEP = "Record a byte-equal library"
NO_PARTNER_STEP = "Record no Mac comparison partner"
CACHE_ENTRIES = "actions/caches?key=native-objects-&per_page=1&ref="
LIBRARY_RUNS = "actions/workflows/product-ci.yml/runs?branch=main&event=workflow_dispatch&per_page=100"


def library_runs(listed, repository):
    """The library runs of main among the listed runs, newest first."""
    return sorted((run for run in listed if run["event"] == "workflow_dispatch" and run["head_branch"] == "main"
                   and run["display_title"] in (RUN_TITLE, CARRY_TITLE, CLEAN_TITLE)
                   and run["head_repository"]["full_name"] == repository),
                  key=lambda run: run["id"], reverse=True)


def byte_check_passed(jobs, rid, run_conclusion):
    # A skip counts only where nothing failed, since a failed build leaves nothing compared.
    found = [job["conclusion"] for job in jobs if job["name"] == f"{COMPARE_JOB}{rid}"]
    return found == ["success"] or found == ["skipped"] and run_conclusion == "success"


def cache_prefix(rid):
    return f"native-objects-v1-build-{rid}-" if rid == MAC_RID else f"native-objects-v2-{rid}-"


def store_key(rid, digest, run_id):
    return f"{cache_prefix(rid)}{digest}-{run_id}"


def store_artifacts(rid):
    return [f"native-objects-{job}-{rid}" for job in STORE_JOBS]


class CacheKind(NamedTuple):
    """The copies of which main keeps one: their name, what follows it, their platform and the names they had before."""
    prefix: str
    suffix: str
    rid: str | None = None
    old_prefixes: tuple[str, ...] = ()


DIGEST = r"[0-9a-f]{64}"
CACHE_KINDS = (
    *(CacheKind(cache_prefix(rid), DIGEST + "-[0-9]+", rid, tuple(f"native-objects-v1-{job}-{rid}-" for job in STORE_JOBS))
      for rid in LINUX_RIDS),
    CacheKind(cache_prefix(WINDOWS_RID), DIGEST + "-[0-9]+", WINDOWS_RID),
    CacheKind(cache_prefix(MAC_RID), DIGEST + "-[0-9]+", MAC_RID),
    *(CacheKind(prefix, DIGEST + "-[0-9]+") for prefix in SHADER_CACHE_PREFIXES),
    CacheKind(SANITIZER_CACHE_PREFIX, "[0-9]+"),
    *(CacheKind(prefix, DIGEST, None, ("nuget-Windows-",) if prefix == NUGET_CACHE_PREFIX else ())
      for prefix in DOWNLOAD_CACHE_PREFIXES),
)


def names(title, rid):
    return re.search(rf"(?<![\w-]){re.escape(rid)}(?![\w-])", title) is not None


def switched_off(issues):
    """The platforms that open switch issues turn off. An issue that names none turns off all of them."""
    if len(issues) >= 100:
        return set(COMPARED_RIDS)
    off = set()
    for issue in issues:
        if "pull_request" not in issue:
            off.update([rid for rid in COMPARED_RIDS if names(issue["title"], rid)] or COMPARED_RIDS)
    return off
