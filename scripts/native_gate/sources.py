"""Give a changed source a new time before a build. Ninja and MSBuild go by time, and a file moved in keeps its old one."""

import os

from .receipts import read_json, stamp, write_json


def renew(gate, name, paths, tools, built, owners=lambda path: ()):
    """Touch every file whose change the last build cannot tell by its time.

    The record names the content and place of each file as the last build found them. built is the time of the newest
    output, by whoever built it, or None without one. owners names the files that stand in for a file that is gone.
    """
    record = gate.state / f"sources-{name}.json"
    known = read_json(record) or {}
    before = known["files"] if known.get("tools") == tools else {}
    root, files = gate.root, gate.tree.files
    seen = {path: [files[path], stamp(root / path)] for path in paths}
    if built is not None:
        old = {path for path, now in seen.items() if before.get(path) != now and now[1] and now[1][1] <= built}
        old.update(owner for path in before.keys() - seen.keys() for owner in owners(path))
        for path in old:
            os.utime(root / path)
            if path in seen:
                seen[path][1] = stamp(root / path)
    write_json(record, {"tools": tools, "files": seen})
