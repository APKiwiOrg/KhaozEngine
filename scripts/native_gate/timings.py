"""Host-wide test timings and the partitions they inform."""

import fcntl
import re
from statistics import median

from .receipts import read_json, write_json
from .tools import cache_folder

CLASS_BUDGET = 100
SPLIT_HEADROOM = 5
# Times grow with the load of the machine, and a new split throws away the receipts of the old one.
RENEW_ABOVE = 150
TEST_STARTUP = 10
KEPT = 5


def class_file(suite):
    return f"{re.sub(r'[^A-Za-z0-9.]+', '-', suite)}.json"


def _recent(name):
    return read_json(cache_folder() / "recent" / name) or {}


def measured(name):
    """The middle of the last times of each entry, which one run on a full machine does not move."""
    return (read_json(cache_folder() / name) or {}) | {entry: median(times) for entry, times in _recent(name).items()}


def remember(samples):
    cache = cache_folder()
    cache.mkdir(parents=True, exist_ok=True)
    with (cache / "timings.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        for name, found in samples.items():
            recent = _recent(name)
            write_json(cache / "recent" / name, recent | {entry: [*recent.get(entry, ()), time][-KEPT:] for entry, time in found.items()})
            # The gates of older branches share this file and read one number for each entry.
            write_json(cache / name, measured(name))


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
