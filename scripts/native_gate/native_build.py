"""One configured native build folder: its products, the files its objects read and the domains a change reaches."""

from collections import namedtuple
import functools
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys

from .binaries import Products, stamp
from .tree import GateError, digest, is_compiled

PRODUCT_RULE = re.compile(r"(.+): \w+_(EXECUTABLE|SHARED_LIBRARY|MODULE_LIBRARY)_LINKER__(.+?)(?:_[A-Z][A-Za-z]*)?")
DEPENDENCY_RECORD = re.compile(r"(\S.*): #deps \d+, deps mtime \d+ \((VALID|STALE)\)")
PUBLIC_NAME = re.compile(r"(?:khaoz_[a-z0-9_]+|KHAOZ_[A-Z0-9_]+)")
OBJECT_TARGET = re.compile(r"(?:^|/)CMakeFiles/([^/]+)\.dir/")

Unit = namedtuple("Unit", "source output arguments directory")
Product = namedtuple("Product", "path target shared")


class Areas:
    """The areas of the native interface, the domain that owns each and the public names in them."""

    def __init__(self, root):
        rows = (root / "native/areas.txt").read_text(encoding="utf-8").splitlines()
        self.domains = dict(row.split() for row in rows)
        self._exports = {name: domain for area, domain in self.domains.items()
                         for name in (root / f"native/exports/{area}.txt").read_text(encoding="utf-8").split()}
        self._prefix = re.compile(rf"khaoz_({'|'.join(sorted(self.domains))})_", re.I)

    @property
    def optional(self):
        return sorted(set(self.domains.values()) - {"core"})

    def owner(self, name):
        """The domain of a public function, type or constant, or None for any other name."""
        prefix = self._prefix.match(name)
        return self._exports.get(name) or (self.domains[prefix[1].lower()] if prefix else None)


class NativeBuild:
    def __init__(self, tree, areas, preset, cache):
        self.tree = tree
        self.areas = areas
        self.preset = preset
        self.folder = tree.root / "native/out/build" / preset
        self._identity_cache = cache / f"identities-{preset}.json"

    @property
    def configured(self):
        return (self.folder / "build.ninja").exists()

    def cached(self, name):
        try:
            text = (self.folder / "CMakeCache.txt").read_text(encoding="utf-8")
        except OSError:
            return ""
        entry = re.search(rf"^{name}:\w+=(.*)$", text, re.M)
        return entry[1] if entry else ""

    @property
    def domains(self):
        return sorted(filter(None, self.cached("KHAOZ_NATIVE_DOMAINS").split(";")))

    def ninja(self, name, *arguments):
        program = self.cached("CMAKE_MAKE_PROGRAM") or "ninja"
        result = subprocess.run([program, "-t", name, *arguments], cwd=self.folder, capture_output=True, text=True)
        if result.returncode != 0:
            raise GateError(f"ninja -t {name} in {self.folder}: {result.stderr.strip()}")
        return result.stdout

    @functools.cached_property
    def products(self):
        """Every program and shared library the folder builds."""
        found = []
        if not self.configured:
            return found
        for line in self.ninja("targets", "all").splitlines():
            if rule := PRODUCT_RULE.fullmatch(line):
                found.append(Product(rule[1], rule[3], rule[2] != "EXECUTABLE"))
        return found

    @functools.cached_property
    def identities(self):
        """The code identity of every product, which debug information and the linker's own choices do not change."""
        for product in self.products:
            if not (self.folder / product.path).exists():
                raise GateError(f"{self.folder / product.path} is missing. Finish the native build first")
        return Products(self.folder, self._identity_cache).identities([product.path for product in self.products])

    @property
    def library(self):
        name = "libkhaoz_native.dylib" if sys.platform == "darwin" else "libkhaoz_native.so"
        return next((product.path for product in self.products if os.path.basename(product.path) == name), name)

    @functools.cached_property
    def units(self):
        """The lint database: one entry for each first party source, without precompiled header options."""
        database = self.folder / "lint/compile_commands.json"
        try:
            entries = json.loads(database.read_text(encoding="utf-8"))
        except OSError as error:
            raise GateError(f"{database} is missing. Finish the native build first") from error
        return [Unit(self.relative(Path(entry["directory"]) / entry["file"]), self._output(entry),
                     entry["arguments"], entry["directory"]) for entry in entries]

    def _output(self, entry):
        path = os.path.join(entry["directory"], entry["output"]) if "output" in entry else ""
        return os.path.relpath(path, self.folder) if path else ""

    @functools.lru_cache(maxsize=None)
    def relative(self, path):
        """A path below the repository as Git names it, any other one as it is."""
        full = os.path.normpath(os.path.join(self.folder, path))
        root = f"{self.tree.root}{os.sep}"
        return full[len(root):] if full.startswith(root) else full

    @functools.cached_property
    def records(self):
        """The files each object read when it was compiled, from ninja's dependency log."""
        if not self.configured:
            return {}
        records, current = {}, None
        for line in self.ninja("deps").splitlines():
            if line.startswith("    "):
                if current is not None:
                    current.append(self.relative(line[4:]))
            elif record := DEPENDENCY_RECORD.fullmatch(line):
                current = records.setdefault(record[1], []) if record[2] == "VALID" else None
        return {output: frozenset(files) for output, files in records.items()}

    @property
    def strangers(self):
        """Files below the repository that an object read and Git does not hold, those of the build folder aside."""
        return sorted(path for path in frozenset().union(*self.records.values())
                      if not os.path.isabs(path) and not path.startswith("native/out/") and path not in self.tree.files)

    def files_read(self, unit):
        """Content ids of all a unit read, or None without a dependency record."""
        record = self.records.get(unit.output)
        if record is None:
            return None
        return {path: self.content(path) for path in record | {unit.source}}

    @functools.lru_cache(maxsize=None)
    def content(self, path):
        if path in self.tree.files:
            return self.tree.files[path]
        full = self.tree.root / path
        if full.is_relative_to(self.tree.root) and full.is_file():
            return hashlib.sha256(full.read_bytes()).hexdigest()
        return digest(stamp(full))

    def readers(self, paths):
        """The units that compile or include one of the paths."""
        wanted = set(paths)
        return [unit for unit in self.units
                if unit.source in wanted or not wanted.isdisjoint(self.records.get(unit.output, ()))]

    def reach(self, path):
        """The domains and shared fixtures a native file can change, or None when nothing tells."""
        if owner := re.fullmatch(r"native/(?:include/khaoz/khaoz_|exports/)(\w+)\.(?:h|txt)", path):
            if owner[1] in self.areas.domains:
                return self._with_users({self.areas.domains[owner[1]]}), set()
        domains, fixtures = set(), set()
        # Few units need every area of the header that includes them all, so a public header counts by its names above.
        shared = {product.target for product in self.products if product.shared} - {"khaoz_native"}
        for output, files in self.records.items():
            if path in files:
                target, source = self._object(output)
                if target in shared:
                    fixtures.add(target)
                if source and "/tests/" not in source:
                    domains.add(self.domain(source))
        if path.startswith("native/src/") and "/tests/" not in path:
            domains.add(self.domain(path))
        if domains or fixtures or path.startswith("native/tests/") or "/tests/" in path:
            return self._with_users(domains), fixtures
        return None

    @staticmethod
    def _object(output):
        """The target of an object and the source it came from, both as CMake spells them in the object's name."""
        match = OBJECT_TARGET.search(output)
        if match is None:
            return "", ""
        inner = output[match.end():]
        source = inner.replace("__/", "") if "__/" in inner else output[:match.start()].strip("/") + "/" + inner
        return match[1], "native/" + source.strip("/")

    def domain(self, source):
        """The domain a source below native/src belongs to. The ABI folder names the area first."""
        folder, _, name = source.removeprefix("native/src/").partition("/")
        if folder == "abi":
            return self.areas.domains.get(re.split(r"[_.]", name)[0], "core")
        return folder if folder in self.areas.domains.values() else "core"

    @functools.cached_property
    def _users(self):
        """Which domains compile against another domain's own headers or name its public interface."""
        users = {}

        def add(used, user):
            if used != user:
                users.setdefault(used, set()).add(user)

        for output, files in self.records.items():
            _, source = self._object(output)
            if source.startswith("native/src/") and "/tests/" not in source:
                for path in files:
                    if path.startswith("native/src/"):
                        add(self.domain(path), self.domain(source))
        sources = [path for path in self.tree.files
                   if path.startswith("native/src/") and is_compiled(path) and "/tests/" not in path]
        for path, text in self.tree.texts(sources).items():
            for name in set(PUBLIC_NAME.findall(text)):
                if owner := self.areas.owner(name):
                    add(owner, self.domain(path))
        return users

    def _with_users(self, domains):
        reached, pending = set(), list(domains)
        while pending:
            domain = pending.pop()
            if domain not in reached:
                reached.add(domain)
                pending.extend(self._users.get(domain, ()))
        return reached


def native_only(path):
    """Tell whether a file reaches managed code only through what the native build produces."""
    name = os.path.basename(path)
    return path.startswith("native/") and (
        is_compiled(path) or name in ("CMakeLists.txt", "CMakePresets.json", ".clang-format", ".clang-tidy")
        or name.endswith((".cmake", ".md")) or path.startswith(("native/exports/", "native/third_party/")))
