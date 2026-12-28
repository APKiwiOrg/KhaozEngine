"""Find the files that name a file, in an include or in a CMake file, on any platform and in any set of domains."""

from collections import defaultdict
import os
from pathlib import Path
import re
import subprocess

INCLUDE_LINE = "^[[:space:]]*#[[:space:]]*(include|include_next|import)[[:space:]]*[<\"]"
INCLUDE = re.compile(r'#\s*(?:include|include_next|import)\s*([<"])([^>"]+)[>"]')
FILE_NAME = re.compile(r"[\w+.-]+\.\w+")
COMMENT = re.compile(r"#.*")
BUILD_FILES = (".cmake", "CMakeLists.txt")


class FileReaders:
    """Paths are strings relative to the root in here, because a run asks for tens of thousands of them."""

    def __init__(self, root, places, changed, loaded):
        """Read the includes and the CMake files in these places.

        A CMake file that the build has loaded is only asked about files that are gone.
        """
        self.root = root
        listed = self.git("ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", *places)
        self.known = set(listed.split("\0")) - {""}
        self.known |= {str(path.relative_to(root)) for path in changed}
        self.named = defaultdict(set)
        for path in self.known:
            self.named[path.rpartition("/")[2]].add(path)
        self.readers = defaultdict(set)
        found = self.git("grep", "--untracked", "-I", "-z", "-E", INCLUDE_LINE, "--", *places,
                         accept=(0, 1))
        for reader, _, text in (line.partition("\0") for line in found.split("\n")):
            if match := INCLUDE.search(text):
                for path in self.targets(reader, *match.groups()):
                    self.readers[path].add(reader)
        for reader in self.known:
            if reader.endswith(BUILD_FILES) and (root / reader).is_file():
                self.read_build_file(reader, root / reader in loaded)

    def read_build_file(self, reader, is_loaded):
        text = COMMENT.sub("", (self.root / reader).read_text(encoding="utf-8", errors="replace"))
        for name in set(FILE_NAME.findall(text)):
            for path in self.named.get(name, ()):
                if not is_loaded or not (self.root / path).exists():
                    self.readers[path].add(reader)

    def git(self, *arguments, accept=(0,)):
        result = subprocess.run(["git", "-C", str(self.root), *arguments], capture_output=True, text=True,
                                encoding="utf-8", errors="replace")
        if result.returncode not in accept:
            raise ValueError(f"git {arguments[0]}: {result.stderr}")
        return result.stdout

    def targets(self, reader, quote, name):
        """Return the file an include names, or each one it can name when the include paths decide."""
        beside = os.path.normpath(f"{reader.rpartition('/')[0]}/{name}").lstrip("/")
        if quote == '"' and beside in self.known:
            return {beside}
        name = name.replace("../", "").removeprefix("./")
        return {path for path in self.named.get(name.rpartition("/")[2], ()) if f"/{path}".endswith(f"/{name}")}

    def all_of(self, path):
        """Return every file that names the path or names such a file. A build file is the end of a chain."""
        start = str(path.relative_to(self.root))
        found, queue = set(), [start]
        for current in queue:
            new = self.readers.get(current, set()) - found
            found |= new
            queue.extend(reader for reader in new if not reader.endswith(BUILD_FILES))
        return {self.root / Path(reader) for reader in found - {start}}
