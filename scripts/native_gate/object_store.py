"""Take the objects of the local dev build from a store that all worktrees of this Mac share."""

import contextlib
import fcntl
import os
from pathlib import Path
import re
import shutil
import subprocess
import time

from .configure_probes import OVERRIDES, apple_toolchain
from .object_store_folder import lock
from .receipts import read_json, write_json
from .tools import result_environment
from .tree import GateError, digest

FORMAT = 1
GIB = 1024 ** 3
# A build adds about two of them, so a store that starts below this one ends below ten.
FULL = 8 * GIB
# With less room on the disk the objects go first.
ROOM = 50 * GIB
LAUNCHER = Path(__file__).resolve().with_name("object_store.sh")
HOOK = "scripts/native_gate/object_store.cmake"
# What of the toolchain decides an object. The rest of that record is about CMake's own search.
TOOLCHAIN = ("system", "developer", "xcode", "sdk", "sdk settings", "toolchain")
SOCKET = "CLANG_CACHE_SCAN_DAEMON_SOCKET_PATH"
# The cache has settings of its own, such as the daemon of another build or a store elsewhere.
FOREIGN = re.compile(f"{OVERRIDES.pattern}|LLVM_CACHE_.*")
START = 10


class StoreUnusable(Exception):
    """Why this build goes without the store. It is never a reason to fail."""


def store_root():
    return Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "khaozengine/native-objects"


def _size(folder):
    """What the files hold on the disk. Another build can remove one meanwhile."""
    total = 0
    for directory, _, names in os.walk(folder):
        for name in names:
            with contextlib.suppress(OSError):
                total += os.lstat(os.path.join(directory, name)).st_blocks * 512
    return total


def empty_store():
    """Remove every object. Returns the bytes, or None when a build uses the store."""
    root = store_root()
    with lock(root, fcntl.LOCK_EX) as held:
        if held is None:
            return None
        held_bytes = _size(root)
        for entry in root.iterdir():
            if entry.is_dir():
                shutil.rmtree(entry, ignore_errors=True)
        return held_bytes


def system_start():
    """What tells one start of this Mac from the next."""
    return subprocess.run(["/usr/sbin/sysctl", "-n", "kern.bootsessionuuid"], capture_output=True, text=True, check=True).stdout.strip()


class ObjectStore:
    """The store for one toolchain: objects, and the record that the toolchain passed the check since the Mac started."""

    def __init__(self, toolchain):
        self.key = digest([FORMAT, *(toolchain[name] for name in TOOLCHAIN)])[:16]
        self.tools = Path(toolchain["toolchain"][0][1]).parent
        self.sdk = toolchain["sdk"]
        self.root = store_root()
        self.folder = self.root / self.key
        self.objects = self.folder / "objects"
        self.checked = self.folder / "checked.json"

    @classmethod
    def choose(cls, gate):
        """The store of this host's toolchain, or why the build is a plain one. Empty when there is nothing to say."""
        if gate.ci or not gate.is_mac or not gate.hides_includes:
            return None, ""
        if not gate.options.object_store:
            return None, "--no-object-store asks for it"
        if own := result_environment(FOREIGN):
            return None, f"the environment sets {', '.join(own)}"
        try:
            toolchain = apple_toolchain(gate.tools)
        except (GateError, OSError, ValueError, subprocess.SubprocessError) as error:
            return None, f"the toolchain could not be read. {error}"
        if toolchain is None:
            return None, "the compiler is not the one of Apple's own toolchain and SDK"
        store = cls(toolchain)
        if missing := [name for name in ("clang", "clang-cache") if not os.access(store.tools / name, os.X_OK)]:
            return None, f"this Xcode has no {' and no '.join(missing)}"
        return store, ""

    def options(self, root):
        """What a configure takes to send each compile through the store. CMake keeps them for when Ninja configures again."""
        return [f"-DCMAKE_PROJECT_khaoz_native_INCLUDE={root / HOOK}", f"-DKHAOZ_OBJECT_STORE={self.objects}",
                f"-DKHAOZ_OBJECT_TOOLS={self.tools}", f"-DKHAOZ_OBJECT_SDK={self.sdk}"]

    def prepare(self, children, scratch):
        """Make room, and let a toolchain prove itself before anything of it is used. Returns what the verdict has to add."""
        from .object_store_check import check

        try:
            proof = {"format": FORMAT, "start": system_start()}
            crowded = self._make_room(proof)
            if read_json(self.checked) != proof:
                check(self, children, scratch)
                write_json(self.checked, proof)
            # Objects without a record are doubtful, so the folder comes after it.
            self.objects.mkdir(parents=True, exist_ok=True)
            return crowded
        except (OSError, subprocess.SubprocessError) as error:
            raise StoreUnusable(f"it could not be prepared. {error}") from error

    def _make_room(self, proof):
        def doubtful():
            return self.objects.exists() and read_json(self.checked) != proof

        # The cache does not compare an object with its hash, so it would hand out one that a crash of the Mac left damaged.
        if wait := doubtful():
            print("the object store is older than the last start of this Mac, so it is emptied as soon as no build uses it", flush=True)
        with lock(self.root, fcntl.LOCK_EX, wait) as held:
            full = _size(self.objects) > FULL or shutil.disk_usage(self.root).free < ROOM
            if held is None:
                return "which has too little room and stays as it is while another build uses it" if full else ""
            for entry in self.root.iterdir():
                if entry.is_dir() and entry != self.folder:
                    shutil.rmtree(entry, ignore_errors=True)
            if full or doubtful():
                shutil.rmtree(self.objects, ignore_errors=True)
                if self.objects.exists():
                    raise StoreUnusable("it could not be emptied")
            return ""

    @contextlib.contextmanager
    def daemon(self, children, socket, objects=None, **options):
        """What lets the compiles inside share the process that reads each header once. It never looks at a file again."""
        command = [str(self.tools / "clang"), "-cc1depscand", "-serve", str(socket), "-cas-args", "-fcas-path", str(objects or self.objects)]
        with children.run(command, daemon=True, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                          **options) as process:
            yield {SOCKET: str(socket)} if answers(socket, process) else {}

    @contextlib.contextmanager
    def session(self, children, scratch):
        """The environment for one Ninja call, whose scan daemon ends with it."""
        socket = Path(scratch) / f"scan-{time.monotonic_ns()}"
        with lock(self.root, fcntl.LOCK_SH) as held:
            # The daemon holds the lock as long as it lives, so nobody empties the store under a compile.
            with self.daemon(children, socket, pass_fds=[held.fileno()]) as environment:
                yield environment


def answers(socket, process):
    """Wait until the daemon listens. Without one each compile reads its headers itself."""
    deadline = time.monotonic() + START
    while time.monotonic() < deadline and process.poll() is None:
        if Path(f"{socket}.sock").exists():
            return True
        time.sleep(0.02)
    return False
