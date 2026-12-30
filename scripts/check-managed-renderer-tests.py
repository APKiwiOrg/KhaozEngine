#!/usr/bin/env python3
"""Fails when the tests that name the managed renderer differ from scripts/managed-renderer-tests.txt."""
import re
import subprocess
import sys
from pathlib import Path

LIST = "scripts/managed-renderer-tests.txt"
GROUPS = ("reads-managed-objects", "paired", "tests-the-choice")
# RendererArm is the same choice in a theory row.
KIND = re.compile(r"\bRenderer(?:Kind|Arm)\s*\.\s*Managed\b")
# The variable can be set through a constant, so a file that names it also counts each "managed" string.
VARIABLE = re.compile(r'\bKE_RENDERER["=]')
VALUE = re.compile(r'"managed"|\bKE_RENDERER=managed\b', re.IGNORECASE)


def is_test_source(path):
    folders = path.split("/")[:-1]
    return path.endswith(".cs") and any(
        folder.endswith(".Tests") or folder.startswith("KhaozEngine.TestSupport")
        or folder in ("test-shared", "KhaozEngine.Gpu.TestKit") for folder in folders)


def mentions(text):
    found = len(KIND.findall(text))
    return found + len(VALUE.findall(text)) if VARIABLE.search(text) else found


def candidates(root):
    """Files that may name the renderer: by the index, and each one whose working copy differs from it."""
    git = ["git", "-C", str(root)]
    # Opening every working copy takes minutes on a machine that scans each open.
    matched = subprocess.run([*git, "grep", "--cached", "--text", "-l", "-z", "-F",
                              "-e", "RendererKind", "-e", "RendererArm", "-e", "KE_RENDERER", "--", "*.cs"],
                             capture_output=True, text=True)
    if matched.returncode not in (0, 1):
        matched.check_returncode()
    changed = subprocess.check_output([*git, "diff", "--name-only", "--no-renames", "-z", "--", "*.cs"], text=True)
    return set(f"{matched.stdout}{changed}".split("\0"))


def found_mentions(root):
    found = candidates(root)
    tracked = subprocess.check_output(["git", "-C", str(root), "ls-files", "-z", "--", "*.cs"], text=True).split("\0")
    counts = {}
    for path in filter(is_test_source, tracked):
        source = root / path
        if (path in found or source.is_symlink()) and source.is_file():
            count = mentions(source.read_text(encoding="utf-8-sig", errors="replace"))
            if count:
                counts[path] = count
    return counts


def read_list(root):
    entries, problems = {}, []
    for number, line in enumerate((root / LIST).read_text(encoding="utf-8").splitlines(), 1):
        if not line.strip() or line.startswith("#"):
            continue
        fields = line.split(None, 3)
        if len(fields) < 3 or not fields[0].isdigit() or int(fields[0]) == 0:
            problems.append(("bad-line", f"{LIST}:{number}", "expected a count above zero, a group, a path and a reason"))
            continue
        count, group, path = int(fields[0]), fields[1], fields[2]
        if path in entries:
            problems.append(("listed-twice", path, "one line a file"))
        if group not in GROUPS:
            problems.append(("unknown-group", path, f"'{group}' is not one of {', '.join(GROUPS)}"))
        if len(fields) < 4:
            problems.append(("empty-reason", path, "say in a few words why the file names the managed renderer"))
        entries[path] = (count, group)
    return entries, problems


def check(root):
    entries, problems = read_list(root)
    counts = found_mentions(root)
    for path, count in sorted(counts.items()):
        listed = entries.get(path, (0, None))[0]
        if count > listed:
            problems.append(("not-listed", path, f"{count} mentions of the managed renderer, {listed} listed. "
                             "Run the test with the default renderer."))
    for path, (listed, _) in sorted(entries.items()):
        if listed > counts.get(path, 0):
            problems.append(("too-high", path, f"{listed} listed, {counts.get(path, 0)} found. Lower the number or remove the line."))
    return entries, problems


def main(argv):
    root = Path(argv[0] if argv else Path(__file__).resolve().parents[1])
    entries, problems = check(root)
    for rule, where, text in problems:
        print(f"check-managed-renderer-tests: [{rule}] {where}: {text}", file=sys.stderr)
    if problems:
        return 1
    for group in GROUPS:
        listed = [count for count, named in entries.values() if named == group]
        print(f"{group}: {len(listed)} files, {sum(listed)} mentions")
    print(f"total: {len(entries)} files, {sum(count for count, _ in entries.values())} mentions")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
