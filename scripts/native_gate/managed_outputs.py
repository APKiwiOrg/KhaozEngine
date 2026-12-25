"""What the built test projects hold, so that a test never runs against output of another tree or library."""

import os
from pathlib import Path
import posixpath
import shutil

from .binaries import stamp
from .receipts import Inputs, read_json, write_json
from .tools import result_environment
from .tree import GateError

LIBRARY_SUFFIXES = (".dylib", ".so")
CONFIGURATION = "Release"


class ManagedOutputs:
    """The build output of each test project, recorded with the inputs it was built from."""

    def __init__(self, gate):
        self.gate = gate
        self._keys = {}

    def _record_path(self, project):
        return self.gate.state / "managed" / f"{Path(project).stem}.json"

    def record(self, project):
        return read_json(self._record_path(project)) or {}

    def inputs(self, project):
        """All a project is built from except the native library, which is only copied beside it."""
        if project not in self._keys:
            gate = self.gate
            feed = gate.root / "local-feed"
            packages = {path.name: stamp(path) for path in feed.glob("*.nupkg")} if feed.is_dir() else {}
            self._keys[project] = (Inputs().files("managed files", gate.projects.inputs(project))
                                   .files("gate scripts", gate.scripts).value("packages", packages)
                                   .value("sdk", gate.tools.dotnet()).value("environment", result_environment()))
        return self._keys[project]

    def folder(self, project):
        """The one output folder that holds the project's program."""
        base = self.gate.root / posixpath.dirname(project) / "bin" / CONFIGURATION
        found = [path.parent for path in base.glob(f"*/{Path(project).stem}.dll")]
        if len(found) != 1:
            raise GateError(f"{project} has {len(found)} Release outputs, expected one")
        return found[0]

    def library(self, project):
        return self.folder(project) / f"{Path(project).stem}.dll"

    @staticmethod
    def contents(folder):
        """The files of a build. Some tests keep scratch files beside them, in folders with a leading dot."""
        found = {}
        for base, folders, names in os.walk(folder):
            folders[:] = [name for name in folders if not name.startswith(".")]
            found.update((os.path.relpath(os.path.join(base, name), folder), stamp(os.path.join(base, name))) for name in names)
        return found

    def state(self, project):
        """Say whether an output is current, needs another native library or must be built."""
        record = self.record(project)
        if record.get("key") != self.inputs(project).key:
            return "stale"
        folder = self.gate.root / record["folder"]
        if not folder.is_dir() or self.contents(folder) != record["files"]:
            return "stale"
        if record["preset"] != self.gate.preset or record["native"] != self.native(project):
            return "restage"
        return "current"

    def native(self, project):
        """The code identity, in this gate's build, of each native file that stands beside a project."""
        staged = self.record(project).get("staged")
        return None if staged is None else {product: self.gate.build.identities.get(product) for product in staged.values()}

    def restage(self, project):
        """Replace the native files of an output that is otherwise current, as the build's staging target would."""
        record = self.record(project)
        folder = self.gate.root / record["folder"]
        for name, product in record["staged"].items():
            shutil.copy2(self.gate.build.folder / product, folder / name)
        self.save(project)

    def save(self, project):
        """Record a fresh output. Every native file in it must come from this gate's native build."""
        build = self.gate.build
        folder = self.folder(project)
        files = self.contents(folder)
        products = {os.path.basename(product.path): product.path for product in build.products}
        staged = {name: products[os.path.basename(name)] for name in files if os.path.basename(name) in products}
        for name, product in staged.items():
            if (folder / name).read_bytes() != (build.folder / product).read_bytes():
                raise GateError(f"{folder / name} is not the {product} of {build.folder.name}")
        write_json(self._record_path(project), {
            "key": self.inputs(project).key, "preset": self.gate.preset, "files": files, "staged": staged,
            "folder": folder.relative_to(self.gate.root).as_posix(),
            "native": {product: build.identities[product] for product in staged.values()},
        })

    def forget(self, project):
        self._record_path(project).unlink(missing_ok=True)

    def require_newer(self, project):
        """Forget an output with a source written after its library. The fault tool goes by time and refuses it."""
        gate = self.gate
        folder = gate.root / (self.record(project).get("folder") or "missing")
        for path in gate.projects.inputs(project):
            owner = gate.projects.owner(path)
            if path.endswith(".cs") and owner:
                library = stamp(folder / f"{Path(owner).stem}.dll")
                if library and (gate.root / path).stat().st_mtime_ns > library[1]:
                    self.forget(project)
                    return
