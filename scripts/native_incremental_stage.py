"""Stage an opt-in local test library from the native gate's development build."""

from datetime import datetime
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile

from native_binary_identity import check_binary_identity
from native_gate.compile_sources import CompileSources
from native_gate.gate import DEV, STATE, Gate, Options, native_preset
from native_gate.native_build import has_native_objects
from native_gate.receipts import read_json, write_json
from native_gate.steps import StepFailed
from native_gate.tools import in_ci
from native_source import git_command, pack_source_identity, verify_contents
from native_stage import abi_version, library_path, sha256

RECEIPT = "incremental-build.json"
RETRY = "Commit or restore the changes under native/ and run the resolver again."


def development_preset(native, rid, host):
    if rid != host or not rid.startswith(("osx-", "linux-")) or in_ci():
        return None
    preset = native_preset(native.parent, rid, ci=False)
    return preset if preset.endswith(DEV) else None


def _file_identity(path):
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode):
        raise ValueError(f"Native inputs must match the committed tree: {path}")
    return [info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns, info.st_ctime_ns]


def checked_source(native, expected_tree=None, *, compile_sources=None):
    record = native.parent / STATE / "verified-host-sources.json"
    known = read_json(record)
    known = known if isinstance(known, dict) else {}
    verified = {}

    def verify(root, tracked):
        parents = {root / name.rpartition("/")[0] for name in tracked}
        if any(parent.resolve() != parent for parent in parents):
            raise ValueError("Native source folders must match the committed tree")
        verified.update((name, [blob, _file_identity(root / name)]) for name, blob in tracked.items())
        if compile_sources is not None:
            for name, (_, identity) in verified.items():
                compile_sources.check_ctime(name, identity[-1])
        changed = {name: blob for name, blob in tracked.items() if known.get(name) != verified[name]}
        verify_contents(root, changed)
        if any(_file_identity(root / name) != verified[name][1] for name in changed):
            raise ValueError("Native inputs changed during source verification")

    try:
        source = pack_source_identity(native, verify=verify)
    except (OSError, ValueError) as error:
        raise ValueError(f"{error}\n{RETRY}") from error
    if expected_tree is not None and source["native_inputs"] != expected_tree:
        raise ValueError(f"The committed native tree changed while resolving the incremental stage. {RETRY}")
    if verified != known:
        write_json(record, verified)
    return source


class IncrementalStage:
    def __init__(self, directory, rid, source, domains, native, preset):
        self.path = directory / f"{rid}-incremental"
        self.native = native
        self.source = source
        self.identity = {"rid": rid, "native_inputs": source["native_inputs"], "domains": domains,
                         "preset": preset, "abi": abi_version(native), "incremental": True}
        self.library = library_path(rid)

    def read(self, stage=None):
        cached = stage is None
        if cached:
            self._check_working_tree()
            stage = self.path
        receipt = json.loads((stage / RECEIPT).read_text(encoding="utf-8"))
        library = stage / self.library
        if (any(receipt.get(key) != value for key, value in self.identity.items()) or library.is_symlink()
                or receipt["library_sha256"] != sha256(library)):
            raise ValueError(f"Incremental stage at {stage} does not match its receipt. Remove it and run the resolver again.")
        check_binary_identity(self.identity["rid"], library)
        if cached:
            self._check_committed_tree()
        return library.parent

    def prefers_build(self):
        folder = self.native / "out/build" / self.identity["preset"]
        if not has_native_objects(folder):
            return False
        main = subprocess.run(
            [*git_command(self.native), "rev-parse", "--verify", "--quiet", "refs/remotes/origin/main:native"],
            capture_output=True, text=True, env={**os.environ, "GIT_NO_LAZY_FETCH": "1"},
        )
        return main.returncode == 0 and main.stdout.strip() != self.identity["native_inputs"]

    def _check_working_tree(self):
        git = git_command(self.native)
        changed = subprocess.check_output([*git, "-c", "core.fileMode=true", "-c", "core.fsmonitor=false",
                                           "diff", "--name-only", "--no-ext-diff", "--", "native"])
        if changed:
            raise ValueError(f"Native inputs must match the committed tree. {RETRY}")

    def _check_committed_tree(self):
        tree = subprocess.run([*git_command(self.native), "rev-parse", "--verify", "--quiet", "HEAD:native"],
                              capture_output=True, text=True)
        if tree.returncode or tree.stdout.strip() != self.identity["native_inputs"]:
            raise ValueError(f"The committed native tree changed while resolving the incremental stage. {RETRY}")

    def build(self):
        from native_gate.jobs import choose_runner
        from native_gate.locks import run_lock
        from native_gate.run import Summary, _build_native, _drop_old_runs
        from native_gate.tree import GateError

        root = self.native.parent
        run = f"{datetime.now():%m%d-%H%M%S-%f}-host-stage"
        expected = self.identity["native_inputs"]
        try:
            with run_lock(root / STATE, run):
                gate = Gate(root, Options(base="HEAD"), run)
                if (gate.tree.git("rev-parse", "HEAD:native").decode().strip() != expected
                        or any(path.startswith("native/") for path in gate.tree.changed_since(self.source["commit"]))):
                    raise ValueError(f"The native inputs changed before the incremental build. {RETRY}")
                if gate.preset != self.identity["preset"] or gate.domains != self.identity["domains"]:
                    raise ValueError(f"The gate's preset or domains changed. {RETRY}")
                _drop_old_runs(gate)
                summary = Summary(gate)
                runner = choose_runner(root, gate.ci, stdout=sys.stderr)
                if not _build_native(gate, runner, summary, target="khaoz_native"):
                    checked_source(self.native, expected)
                    self._check_working_tree()
                    detail = summary.rows[0].get("reason")
                    raise ValueError(f"The native gate build failed. {detail or f'See {gate.run}'}")
                return self._publish(Path(gate.build_folder.product("khaoz_native")), CompileSources(gate))
        except (GateError, StepFailed) as error:
            raise ValueError(str(error)) from error

    def _publish(self, product, compile_sources):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".incremental-", dir=self.path.parent) as directory:
            stage = Path(directory) / "stage"
            library = stage / self.library
            library.parent.mkdir(parents=True)
            shutil.copyfile(product, library)
            subprocess.run([sys.executable, "-B", str(self.native / "scripts/check-native-abi.py"),
                            "--binary", self.identity["rid"], str(library), "--domains=" + ";".join(self.identity["domains"])],
                           stdout=sys.stderr, check=True)
            receipt = {**self.identity, "library_sha256": sha256(library)}
            (stage / RECEIPT).write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
            self.read(stage)
            checked_source(self.native, self.identity["native_inputs"], compile_sources=compile_sources)
            self._check_working_tree()
            try:
                stage.rename(self.path)
            except OSError:
                if not self.path.is_dir():
                    raise
                return self.read()
        return (self.path / self.library).parent
