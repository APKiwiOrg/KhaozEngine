"""Make a build see every change. Ninja and MSBuild go by time, and a file moved in keeps its old one."""

import os
import re

from .receipts import read_json, write_json

GAP = rb"(?:[ \t\v\f]|/\*.*?\*/)*"
INCLUDE = re.compile(rb"(?:#|%:)" + GAP + rb"include(?:_next)?" + GAP + rb'(?:"([^"\r\n]+)"|<([^>\r\n]+)>)', re.DOTALL)
CONTINUATION = re.compile(rb"\\\r?\n")


def include_readers(root, paths, added):
    """Find files with a literal include that could now resolve to a different header."""
    names = {path.rsplit("/", 1)[-1].casefold() for path in added}
    for path in paths:
        file = root / path
        if file.is_symlink() or not file.is_file():
            continue
        source = CONTINUATION.sub(b"", file.read_bytes())
        if any(os.fsdecode((quoted or angled).replace(b"\\", b"/").rsplit(b"/", 1)[-1]).casefold() in names
               for quoted, angled in INCLUDE.findall(source)):
            yield path


def _stamp(path):
    """What stat knows of a source. The change time alone tells a file that a rename took away and brought back."""
    try:
        info = os.stat(path)
    except OSError:
        return None
    return [info.st_size, info.st_mtime_ns, info.st_ino, info.st_ctime_ns]


def renew(gate, name, paths, tools, outputs, owners=lambda path: (), *, added_readers=None):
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
    seen = {path: [files[path], _stamp(root / path)] for path in paths}
    if outputs:
        built = max(output.stat().st_mtime_ns for output in outputs)
        old = {path for path, now in seen.items() if before.get(path) != now and now[1] and now[1][1] <= built}
        old.update(owner for path in before.keys() - seen.keys() for owner in owners(path))
        if added_readers and (added := seen.keys() - before.keys()):
            old.update(added_readers(root, seen, added))
        for path in old:
            os.utime(root / path)
            if path in seen:
                seen[path][1] = _stamp(root / path)
    write_json(record, {"tools": tools, "files": seen})
