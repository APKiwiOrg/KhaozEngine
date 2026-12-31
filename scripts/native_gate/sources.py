"""Make a build see every change. Ninja and MSBuild go by time, and a file moved in keeps its old one."""

import os

from .receipts import read_json, write_json


def include_readers(tree, paths):
    """The native files that name one of these files, since an include in them may find another file from now on.

    A macro can hold or quote the name, so it counts anywhere. A document or a plain word also stands in many comments, so
    it counts only with the mark that closes an include.
    """
    names = sorted({path.rsplit("/", 1)[-1] for path in paths})
    words = [name + mark for name in names for mark in ('">' if "." not in name or name.casefold().endswith(".md") else ("",))]
    return tree.names("grep", "--cached", "-l", "-z", "-i", "-F", *(part for word in words for part in ("-e", word)),
                      "--", "native", passes=(0, 1))


def _stamp(path):
    """What stat knows of a source. The change time alone tells a file that a rename took away and brought back."""
    try:
        info = os.stat(path)
    except OSError:
        return None
    return [info.st_size, info.st_mtime_ns, info.st_ino, info.st_ctime_ns]


def sources_record(gate, name):
    return gate.state / f"sources-{name}.json"


def renew(gate, name, paths, tools, outputs, owners=lambda path: (), readers=lambda paths: (), doubtful=()):
    """Give each file whose change the last build cannot tell by its time a new one.

    The record names the content and place of each file as the last build found them. Without a record for these tools
    the outputs go, whose absence makes the build start over. owners names the files that stand in for one that is gone,
    and readers those that new and doubtful files may change.
    """
    record = sources_record(gate, name)
    known = read_json(record) or {}
    root, files = gate.root, gate.tree.files
    if known.get("tools") != tools:
        for output in outputs:
            output.unlink()
        known, outputs = {"files": {}}, []
    before = known["files"]
    seen = {path: [files[path], _stamp(root / path)] for path in paths}
    if outputs:
        built = max(output.stat().st_mtime_ns for output in outputs)
        old = {path for path, now in seen.items() if before.get(path) != now and now[1] and now[1][1] <= built}
        old.update(owner for path in before.keys() - seen.keys() for owner in owners(path))
        if unsure := (seen.keys() - before.keys()).union(doubtful):
            old.update(path for path in readers(unsure) if seen[path][1])
        for path in old:
            os.utime(root / path)
            if path in seen:
                seen[path][1] = _stamp(root / path)
    write_json(record, {"tools": tools, "files": seen})
