"""Content ids of the working tree, changed files against a commit, and path patterns."""

from functools import lru_cache
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess

COMPILED_SUFFIXES = (".c", ".cc", ".cpp", ".h", ".hh", ".hpp", ".inc", ".inl", ".m", ".mm")


class GateError(Exception):
    """A gate that cannot give a verdict, as opposed to a step that failed."""


def digest(value):
    text = json.dumps(value, sort_keys=True, separators=(",", ":"))
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def is_compiled(path):
    return path.endswith(COMPILED_SUFFIXES)


@lru_cache(maxsize=None)
def _expression(pattern, anywhere):
    parts = []
    for token in re.split(r"(\*\*/|\*\*|\*|\?)", pattern):
        parts.append({"**/": "(?:.*/)?", "**": ".*", "*": "[^/]*", "?": "[^/]"}.get(token, re.escape(token)))
    prefix = "(?:.*/)?" if anywhere and "/" not in pattern else ""
    return re.compile(prefix + "".join(parts))


def matches(path, patterns, anywhere=False):
    """Match Git style patterns. With anywhere, a pattern without a slash matches a name in any folder."""
    return any(_expression(pattern, anywhere).fullmatch(path) for pattern in patterns)


class Tree:
    """Every tracked and untracked file that Git does not ignore, by its content id."""

    def __init__(self, root):
        self.root = Path(root)
        self.dirty = set()
        self.files = self._read()

    def git(self, *arguments, data=None, check=True):
        result = subprocess.run(["git", "-C", str(self.root), *arguments], input=data, capture_output=True)
        if check and result.returncode != 0:
            raise GateError(f"git {' '.join(arguments[:3])}: {result.stderr.decode('utf-8', 'replace').strip()}")
        return result.stdout if check else result

    def _names(self, *arguments):
        return [os.fsdecode(name) for name in self.git(*arguments).split(b"\0") if name]

    def _read(self):
        files = {}
        for record in self._names("ls-files", "-s", "-z"):
            details, _, path = record.partition("\t")
            _, blob, stage = details.split()
            if stage != "0":
                raise GateError(f"{path} has an unresolved merge")
            files[path] = blob
        self.dirty = self._changed_on_disk()
        regular = []
        for path in sorted(self.dirty):
            full = self.root / path
            if full.is_symlink():
                files[path] = digest(os.readlink(full))
            elif full.is_file():
                if "\n" in path:
                    raise GateError(f"Cannot read a path with a line break: {path!r}")
                regular.append(path)
            else:
                files.pop(path, None)
        if regular:
            blobs = self.git("hash-object", "--stdin-paths", data=os.fsencode("\n".join(regular) + "\n")).split()
            files.update(zip(regular, (blob.decode() for blob in blobs)))
        return files

    def _changed_on_disk(self):
        # Git keeps a cache of untracked folders for this form of status only. Listing them anew takes seconds.
        changed, folders = set(), []
        for record in self._names("--no-optional-locks", "status", "--porcelain", "-z", "--no-renames"):
            path = record[3:]
            if path.endswith("/"):
                folders.append(path)
            elif record[1] != " ":
                changed.add(path)
        if folders:
            changed.update(self._names("ls-files", "--others", "--exclude-standard", "-z", "--", *folders))
        return changed

    @property
    def digest(self):
        return digest(self.files)

    def select(self, accept):
        return {path: blob for path, blob in self.files.items() if accept(path)}

    def changed_since(self, commit):
        """Every path whose content differs from the commit, deleted ones included."""
        before = {}
        for record in self._names("ls-tree", "-r", "-z", commit):
            details, _, path = record.partition("\t")
            before[path] = details.split()[2]
        return {path for path in before.keys() | self.files.keys() if before.get(path) != self.files.get(path)}

    def commit(self, ref):
        return self.git("rev-parse", "--verify", f"{ref}^{{commit}}").decode().strip()

    def fork(self, ref):
        """The commit this branch left ref at."""
        return self.git("merge-base", self.commit(ref), "HEAD").decode().strip()

    def contains(self, ancestor, commit):
        return self.git("merge-base", "--is-ancestor", ancestor, commit, check=False).returncode == 0

    def commit_time(self, commit):
        return int(self.git("show", "-s", "--format=%ct", commit))

    def before(self, commit, path):
        """The text a commit holds at a path, or None."""
        result = self.git("cat-file", "blob", f"{commit}:{path}", check=False)
        return result.stdout.decode("utf-8", "replace") if result.returncode == 0 else None

    def texts(self, paths):
        """Read many files, from the object store where the working file is unchanged."""
        texts = {}
        clean = []
        for path in paths:
            if path in self.dirty:
                texts[path] = (self.root / path).read_text(encoding="utf-8", errors="replace")
            elif path in self.files:
                clean.append(path)
        output = self.git("cat-file", "--batch", data="".join(f"{self.files[path]}\n" for path in clean).encode())
        position = 0
        for path in clean:
            end = output.index(b"\n", position)
            size = int(output[position:end].split()[2])
            texts[path] = output[end + 1:end + 1 + size].decode("utf-8", "replace")
            position = end + size + 2
        return texts
