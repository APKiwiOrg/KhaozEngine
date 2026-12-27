"""Host-wide test timings and the partitions they inform."""

import fcntl
import re

from .receipts import read_json, write_json
from .tools import cache_folder

CLASS_BUDGET = 100
SPLIT_HEADROOM = 5
# Times grow with the load of the machine, and a new split throws away the receipts of the old one.
RENEW_ABOVE = 150
TEST_STARTUP = 10


def class_file(suite):
    return f"{re.sub(r'[^A-Za-z0-9.]+', '-', suite)}.json"


def measured(name):
    return read_json(cache_folder() / name) or {}


def remember(samples):
    cache = cache_folder()
    cache.mkdir(parents=True, exist_ok=True)
    with (cache / "timings.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        for name, found in samples.items():
            write_json(cache / name, measured(name) | found)


def class_parts(suite, weights):
    """Keep a split until it misses a measured class or one part takes far too long."""
    saved = cache_folder() / "splits" / class_file(suite)
    parts = read_json(saved) or []
    if _fits(parts, weights):
        return parts

    budget = CLASS_BUDGET - SPLIT_HEADROOM if sum(weights.values()) > CLASS_BUDGET else CLASS_BUDGET
    bins = []
    for name, seconds in sorted(weights.items(), key=lambda item: (-item[1], item[0])):
        for entry in bins:
            if entry[0] + seconds <= budget:
                entry[0] += seconds
                entry[1].append(name)
                break
        else:
            bins.append([seconds, [name]])
    parts = [sorted(names) for _, names in bins]
    if len(parts) > 1 or saved.exists():
        write_json(saved, parts)
    return parts


def _fits(parts, weights):
    return (weights.keys() <= {name for part in parts for name in part}
            and all(len(part) == 1 or sum(weights.get(name, 0) for name in part) <= RENEW_ABOVE for part in parts))
