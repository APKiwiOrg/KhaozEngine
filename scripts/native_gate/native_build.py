"""One native build folder: what it links, what it compiles and the files each object read."""

from collections import namedtuple
import functools
import json
import os
from pathlib import Path
import re
import subprocess

from .receipts import stamp
from .tree import GateError

PRODUCT = re.compile(r"(.+): \w+_(?:EXECUTABLE|SHARED_LIBRARY|MODULE_LIBRARY)_LINKER__(.+?)(?:_[A-Z][A-Za-z]*)?")
DEPENDENCY_RECORD = re.compile(r"(\S.*): #deps \d+, deps mtime (\d+) \((VALID|STALE)\)")
DATABASE = "lint/compile_commands.json"

Unit = namedtuple("Unit", "source output arguments directory")


def has_native_objects(folder):
    """Tell whether a completed configure has left native objects in this folder."""
    if not all((folder / name).is_file() for name in ("CMakeCache.txt", "build.ninja")):
        return False
    try:
        with (folder / ".ninja_log").open(encoding="utf-8", errors="replace") as log:
            for row in log:
                fields = row.split("\t")
                if len(fields) == 5 and fields[3].endswith(".o"):
                    path = Path(fields[3])
                    if not path.is_absolute() and ".." not in path.parts and (folder / path).is_file():
                        return True
    except OSError:
        return False
    return False


class NativeBuild:
    def __init__(self, tree, preset):
        self.tree = tree
        self.folder = tree.root / "native/out/build" / preset

    def ninja(self, name, *arguments):
        result = subprocess.run(["ninja", "-t", name, *arguments], cwd=self.folder, capture_output=True, text=True)
        if result.returncode != 0:
            raise GateError(f"ninja -t {name} in {self.folder}: {result.stderr.strip()}")
        return result.stdout

    @functools.cached_property
    def products(self):
        """Every program and shared library of the folder by the name of its target."""
        if not (self.folder / "build.ninja").exists():
            return {}
        rules = map(PRODUCT.fullmatch, self.ninja("targets", "all").splitlines())
        return {rule[2]: self.folder / rule[1] for rule in rules if rule}

    def product(self, target):
        if target not in self.products:
            raise GateError(f"The native build has no {target}")
        return str(self.products[target])

    def stamps(self):
        """What stat knows of all that a build leaves for other steps. Ninja's log changes with every build."""
        paths = [self.folder / name for name in ("CMakeCache.txt", "build.ninja", ".ninja_log", DATABASE)]
        return {str(path): stamp(path) for path in (*paths, *self.products.values())}

    @functools.cached_property
    def units(self):
        """The lint database by source: one entry for each first party source, without precompiled header options."""
        entries = json.loads((self.folder / DATABASE).read_text(encoding="utf-8"))
        units = [Unit(self._relative(Path(entry["directory"]) / entry["file"]), self._output(entry), entry["arguments"],
                      entry["directory"]) for entry in entries]
        return {unit.source: unit for unit in units}

    def _output(self, entry):
        return os.path.relpath(os.path.join(entry["directory"], entry["output"]), self.folder) if "output" in entry else ""

    @functools.lru_cache(maxsize=None)
    def _relative(self, path):
        """A path below the repository as Git names it, any other one as it is."""
        full = os.path.normpath(os.path.join(self.folder, path))
        return full.removeprefix(f"{self.tree.root}{os.sep}")

    @functools.cached_property
    def records(self):
        """The files each object read when it was compiled, from ninja's dependency log."""
        records, current = {}, None
        for line in self.ninja("deps").splitlines():
            if line.startswith("    "):
                if current is not None:
                    current.append(self._relative(line[4:]))
            elif record := DEPENDENCY_RECORD.fullmatch(line):
                current = records.setdefault(record[1], []) if record[3] == "VALID" else None
        return {output: frozenset(files) for output, files in records.items()}

    def strangers(self, since, started):
        """Files below native/ that Git does not know and that an object compiled since then has read.

        Ninja itself compiles an object from before the start again if its file is gone.
        """
        lines, compiled = {}, 0
        for line in self.ninja("deps").splitlines():
            if line.startswith("    "):
                if compiled > since:
                    lines[line] = max(compiled, lines.get(line, 0))
            elif record := DEPENDENCY_RECORD.fullmatch(line):
                compiled = int(record[2])
        # A compiler names a file by the way it took, which can lead through a link or spell a folder in another case.
        known = {path.casefold() for path in self.tree.files}
        native, strange = f"{os.path.realpath(self.tree.root)}/native/".casefold(), set()
        for line, compiled in lines.items():
            path = self._relative(line[4:])
            if path in self.tree.files:
                continue
            full = os.path.join(self.tree.root, path)
            real = os.path.realpath(full).casefold()
            below = f"native/{real.removeprefix(native)}"
            if (real.startswith(native) and not below.startswith("native/out/") and below not in known
                    and (compiled > started or os.path.exists(full))):
                strange.add(path)
        return strange

    def files_read(self, source):
        """The content of all that a source and its headers are, as far as Git holds them, and stamps of the rest."""
        paths = self.records.get(self.units[source].output)
        if paths is None:
            raise GateError(f"{source} has no dependency record in {self.folder}")
        return {path: self.tree.files.get(path) or stamp(self.tree.root / path) for path in paths | {source}}

    def readers(self, path):
        """The sources of the lint database that include a file, the one with the fewest files first."""
        found = [unit for unit in self.units.values() if path in self.records.get(unit.output, ())]
        return [unit.source for unit in sorted(found, key=lambda unit: (len(self.records[unit.output]), unit.source))]

    def readers_by_definitions(self, path):
        """One reader for each set of macros on the command line, because a line of the file can depend on any of them."""
        sets = {}
        for source in self.readers(path):
            sets.setdefault(frozenset(word for word in self.units[source].arguments if word.startswith("-D")), source)
        return list(sets.values())
