"""Make a build see every change. Ninja and MSBuild go by time, and a file moved in keeps its old one."""

import os

from .receipts import read_json, stamp, write_json


def renew(gate, name, paths, tools, outputs, owners=lambda path: ()):
    """Give each file whose change the last build cannot tell by its time a new one.

    The record names the content and place of each file as the last build found them. Without a record for these tools
    the outputs go, whose absence makes the build start over. owners names the files that stand in for one that is gone.
    """
    record = gate.state / f"sources-{name}.json"
    known = read_json(record) or {}
    root, files = gate.root, gate.tree.files
    if known.get("tools") != tools:
        for output in outputs:
            output.unlink()
        known, outputs = {"files": {}}, []
    before = known["files"]
    seen = {path: [files[path], stamp(root / path)] for path in paths}
    if outputs:
        built = max(output.stat().st_mtime_ns for output in outputs)
        old = {path for path, now in seen.items() if before.get(path) != now and now[1] and now[1][1] <= built}
        old.update(owner for path in before.keys() - seen.keys() for owner in owners(path))
        for path in old:
            os.utime(root / path)
            if path in seen:
                seen[path][1] = stamp(root / path)
    write_json(record, {"tools": tools, "files": seen})
