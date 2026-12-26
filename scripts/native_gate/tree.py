"""The working tree as Git would commit it: a content id for each path, changes against a commit, and path patterns."""

from functools import cached_property, lru_cache
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess

COMPILED_SUFFIXES = (".c", ".cc", ".cpp", ".h", ".hh", ".hpp", ".inc", ".inl", ".m", ".mm")
PLAIN = "100644"
# The answers must not depend on how the user set up Git.
SETTINGS = ("status.showUntrackedFiles=normal", "core.fileMode=true", "core.untrackedCache=true", "core.fsmonitor=false",
            "core.hooksPath=/dev/null", "core.autocrlf=false", "core.safecrlf=false")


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


def _entries(records):
    """Content ids from ls-files -s or ls-tree. A file that is not plain counts with its mode."""
    files = {}
    for record in records:
        details, _, path = record.partition("\t")
        mode, *words = details.split()
        blob = words[1] if words[0] in ("blob", "commit") else words[0]
        files[path] = blob if mode == PLAIN else f"{blob} {mode}"
    return files


class Tree:
    """Every file that Git tracks or does not ignore, as the last refresh found it.

    The gate has an index of its own, which holds the working tree. New files count without a git add, and all parts of
    a run read what its start found. Contents that no commit has yet go to an object folder beside that index.
    """

    def __init__(self, root, state, refresh=True):
        self.root = Path(root)
        self._index = state / "index"
        objects = state / "objects"
        objects.mkdir(parents=True, exist_ok=True)
        self.environment = {"GIT_INDEX_FILE": str(self._index), "GIT_OBJECT_DIRECTORY": str(objects),
                            "GIT_ALTERNATE_OBJECT_DIRECTORIES": self._path("objects")}
        if refresh:
            self._refresh()
        self.files = _entries(self._names("ls-files", "-s", "-z"))

    def _path(self, name):
        found = self.git("rev-parse", "--git-path", name, own=False).decode().strip()
        return os.path.normpath(self.root / found)

    def git(self, *arguments, data=None, passes=(0,), own=True, literal=True):
        """The output of a Git command, or an error when it exits with another code than these."""
        settings = [word for setting in SETTINGS for word in ("-c", setting)]
        result = subprocess.run(["git", "-C", str(self.root), *settings, *arguments], input=data, capture_output=True,
                                env={**os.environ, "GIT_LITERAL_PATHSPECS": "1" if literal else "0",
                                     **(self.environment if own else {})})
        if result.returncode not in passes:
            raise GateError(f"git {' '.join(arguments[:3])}: {result.stderr.decode('utf-8', 'replace').strip()}")
        return result.stdout

    def _names(self, *arguments, **options):
        return [os.fsdecode(name) for name in self.git(*arguments, **options).split(b"\0") if name]

    @cached_property
    def tracked(self):
        """The paths in the user's own index."""
        return set(self._names("ls-files", "-z", own=False))

    def _refresh(self):
        """Bring the gate's index up to the working tree."""
        if unmerged := self._names("ls-files", "-u", "-z", own=False):
            raise GateError(f"{unmerged[0].partition(chr(9))[2]} has an unresolved merge")
        if not self._index.exists():
            # The user's index knows size and time of every file, so Git need not read them all again.
            shutil.copyfile(self._path("index"), self._index)
        hidden = [record[2:] for record in self._names("ls-files", "-v", "-z") if record[0].islower() or record[0] == "S"]
        for flag in ("--no-assume-unchanged", "--no-skip-worktree") if hidden else ():
            self._feed(hidden, "update-index", flag, "-z", "--stdin")
        mine = set(self._names("ls-files", "-z"))
        forced = [path for path in self.tracked - mine if os.path.lexists(self.root / path)]
        self._feed(forced, "add", "--force", "--pathspec-from-file=-", "--pathspec-file-nul")
        ignored = self._names("check-ignore", "--no-index", "-z", "--stdin", data=_joined(mine - self.tracked), literal=False,
                              passes=(0, 1))
        self._feed(ignored, "update-index", "--force-remove", "-z", "--stdin")
        self._feed(self.moved(), "add", "--all", "--pathspec-from-file=-", "--pathspec-file-nul")

    def _feed(self, paths, *command):
        if paths:
            self.git(*command, data=_joined(paths))

    def moved(self):
        """Paths that differ from the last refresh. An untracked folder counts as one."""
        records = self._names("status", "--porcelain", "-z", "--no-renames")
        return {record[3:] for record in records if record[1] != " "}

    def select(self, accept):
        return {path: content for path, content in self.files.items() if accept(path)}

    def changed_since(self, commit):
        """Every path whose content or mode differs from the commit, deleted ones included."""
        before = _entries(self._names("ls-tree", "-r", "-z", commit))
        return {path for path in before.keys() | self.files.keys() if before.get(path) != self.files.get(path)}

    def commit(self, ref):
        return self.git("rev-parse", "--verify", f"{ref}^{{commit}}").decode().strip()

    def fork(self, ref):
        """The commit this branch left ref at."""
        return self.git("merge-base", self.commit(ref), "HEAD").decode().strip()

    def contains(self, ancestor, commit):
        """Tell whether a commit builds on another. One that Git no longer has does not."""
        return self.git("merge-base", ancestor, commit, passes=(0, 1, 128)).decode().strip() == self.commit(ancestor)

    def commit_time(self, commit):
        return int(self.git("show", "-s", "--format=%ct", commit))

    def before(self, commit, path):
        """The text a commit holds at a path, or None."""
        entry = self.git("ls-tree", "-z", commit, "--", path).decode()
        return self.git("cat-file", "blob", entry.split()[2]).decode("utf-8", "replace") if entry else None

    def texts(self, paths):
        """Read many files from the object store."""
        present = [path for path in paths if path in self.files]
        output = self.git("cat-file", "--batch", data="".join(f"{self.files[path].split()[0]}\n" for path in present).encode())
        texts, position = {}, 0
        for path in present:
            end = output.index(b"\n", position)
            size = int(output[position:end].split()[2])
            texts[path] = output[end + 1:end + 1 + size].decode("utf-8", "replace")
            position = end + size + 2
        return texts


def _joined(paths):
    return b"".join(os.fsencode(path) + b"\0" for path in sorted(paths))
