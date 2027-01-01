"""Names and rules that Product CI and the workflow on main share about the native object caches."""

import re

# Only these platforms have an object cache, and only these events compile from it.
LINUX_RIDS = ("linux-x64", "linux-arm64")
MAC_RID = "osx-arm64"
COMPARED_RIDS = (*LINUX_RIDS, MAC_RID)
TAKEOVER_RIDS = (MAC_RID, "win-x64")
REUSE_EVENTS = ("pull_request", "merge_group")
CACHE_JOBS = ("build", "worlddata")
SANITIZER_CACHE_PREFIX = "native-sanitizer-objects-v1-"
SHADER_CACHE_PREFIXES = tuple(f"shader-stages-v1-{platform}-"
                              for platform in ("Linux-X64", "Linux-ARM64", "macOS-ARM64", "Windows-X64"))
# Each change of their inputs stores one more complete copy. No other kind of download is ever trimmed.
DOWNLOAD_CACHE_PREFIXES = ("nuget-Windows-", *(f"native-build-tool-archives-{rid}-" for rid in (*COMPARED_RIDS, "win-x64")))
KEPT_CACHE_ENTRIES = 1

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


def cache_prefix(job, rid):
    return f"native-objects-v1-{job}-{rid}-"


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
