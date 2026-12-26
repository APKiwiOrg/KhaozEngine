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
SETTINGS = {"status.showUntrackedFiles": "all", "core.fileMode": "true", "core.ignoreCase": "false", "core.untrackedCache": "true",
            "core.fsmonitor": "false", "core.hooksPath": "/dev/null", "core.autocrlf": "false", "core.safecrlf": "false",
            "core.whitespace": "trailing-space,space-before-tab"}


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
        paths = self.git("rev-parse", "--git-path", "index", "--git-path", "objects", own=False).decode().splitlines()
        self._user_index, user_objects = (os.path.normpath(self.root / path) for path in paths)
        self.environment = {"GIT_INDEX_FILE": str(self._index), "GIT_OBJECT_DIRECTORY": str(objects),
                            "GIT_ALTERNATE_OBJECT_DIRECTORIES": user_objects, "GIT_CONFIG_COUNT": str(len(SETTINGS))}
        for number, (name, value) in enumerate(SETTINGS.items()):
            self.environment |= {f"GIT_CONFIG_KEY_{number}": name, f"GIT_CONFIG_VALUE_{number}": value}
        if refresh:
            self._refresh()
        self.files = _entries(self._names("ls-files", "-s", "-z"))
        if refresh and (old := self._old_spellings()):
            self._feed(old, "update-index", "--force-remove", "-z", "--stdin")
            self.files = {path: content for path, content in self.files.items() if path not in old}

    def git(self, *arguments, data=None, passes=(0,), own=True, literal=True):
        """The output of a Git command, or an error when it exits with another code than these."""
        result = subprocess.run(["git", "-C", str(self.root), *arguments], input=data, capture_output=True,
                                env={**os.environ, "GIT_LITERAL_PATHSPECS": "1" if literal else "0",
                                     **(self.environment if own else {})})
        if result.returncode not in passes:
            raise GateError(f"git {' '.join(arguments[:3])}: {result.stderr.decode('utf-8', 'replace').strip()}")
        return result.stdout

    def _names(self, *arguments, **options):
        return [os.fsdecode(name) for name in self.git(*arguments, **options).split(b"\0") if name]

    def _tracked(self):
        """The paths in the user's own index."""
        paths = set()
        for record in self._names("ls-files", "-s", "-z", own=False):
            details, _, path = record.partition("\t")
            if not details.endswith(" 0"):
                raise GateError(f"{path} has an unresolved merge")
            paths.add(path)
        return paths

    def _refresh(self):
        """Bring the gate's index up to the working tree."""
        tracked = self._tracked()
        if not self._index.exists():
            # The user's index knows size and time of every file, so Git need not read them all again.
            shutil.copyfile(self._user_index, self._index)
        flags = {record[2:]: record[0] for record in self._names("ls-files", "-v", "-z")}
        hidden = [path for path, flag in flags.items() if flag.islower() or flag == "S"]
        for flag in ("--no-assume-unchanged", "--no-skip-worktree"):
            self._feed(hidden, "update-index", flag, "-z", "--stdin")
        mine = flags.keys()
        forced = [path for path in tracked - mine if os.path.lexists(self.root / path)]
        self._feed(forced, "add", "--force", "--pathspec-from-file=-", "--pathspec-file-nul")
        extra = mine - tracked
        ignored = self._names("check-ignore", "--no-index", "-z", "--stdin", data=_joined(extra), literal=False,
                              passes=(0, 1)) if extra else []
        self._feed(ignored, "update-index", "--force-remove", "-z", "--stdin")
        self._feed(self.moved(), "add", "--all", "--pathspec-from-file=-", "--pathspec-file-nul")

    def _old_spellings(self):
        """Paths of files that were renamed in case only. On a disk that ignores case they still answer to their old name."""
        groups = {}
        for path in self.files:
            groups.setdefault(path.casefold(), []).append(path)
        return [path for group in groups.values() if len(group) > 1 for path in group if not self._is_spelled(path)]

    def _is_spelled(self, path):
        folder = self.root
        for name in path.split("/"):
            if name not in os.listdir(folder):
                return False
            folder = folder / name
        return True

    def _feed(self, paths, *command):
        if paths:
            self.git(*command, data=_joined(paths))

    def moved(self):
        """Paths that differ from the last refresh."""
        records = self._names("status", "--porcelain", "-z", "--no-renames")
        return {record[3:] for record in records if record[1] != " "}

    def changed_since(self, commit):
        """Every path whose content or mode differs from the commit, deleted ones included."""
        before = _entries(self._names("ls-tree", "-r", "-z", commit))
        return {path for path in before.keys() | self.files.keys() if before.get(path) != self.files.get(path)}

    def commit(self, ref):
        return self.git("rev-parse", "--verify", f"{ref}^{{commit}}").decode().strip()

    @cached_property
    def head(self):
        return self.commit("HEAD")

    def fork(self, ref):
        """The commit this branch left ref at."""
        return self.git("merge-base", ref, "HEAD").decode().strip()

    def commit_time(self, commit):
        return int(self.git("show", "-s", "--format=%ct", commit))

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
