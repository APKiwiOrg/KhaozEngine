"""Names and rules that Product CI and the workflow on main share about the native object caches."""

import re

# Only these platforms have an object cache, and only these events compile from it.
LINUX_RIDS = ("linux-x64", "linux-arm64")
TAKEOVER_RIDS = ("osx-arm64", "win-x64")
REUSE_EVENTS = ("pull_request", "merge_group")
CACHE_JOBS = ("build", "worlddata")

SWITCH_LABEL = "native-object-cache-off"
FINDING = "native-object-compare"
RUN_TITLE = "Product CI native library"
COMPARE_JOB = "Test: native-object-bytes-"
EQUAL_STEP = "Record a byte-equal library"


def cache_prefix(job, rid):
    return f"native-objects-v1-{job}-{rid}-"


def names(title, rid):
    return re.search(rf"(?<![\w-]){re.escape(rid)}(?![\w-])", title) is not None


def switched_off(issues):
    """The platforms that open switch issues turn off. An issue that names none turns off all of them."""
    if len(issues) >= 100:
        return set(LINUX_RIDS)
    off = set()
    for issue in issues:
        if "pull_request" not in issue:
            off.update([rid for rid in LINUX_RIDS if names(issue["title"], rid)] or LINUX_RIDS)
    return off
