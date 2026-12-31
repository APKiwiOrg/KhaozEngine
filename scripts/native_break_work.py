"""Private scratch directories, including recovery of a run whose owner was killed."""

from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import fcntl
import os
from pathlib import Path
import shutil
import stat
import tempfile

from native_break_faults import ROOT
from native_break_runs import clone

MARK = ".made-by-native-break"


def private_folder(path):
    if path.resolve().is_relative_to(ROOT):
        raise ValueError(f"{path} is inside the tree")
    path.mkdir(mode=0o700, exist_ok=True)
    status = path.lstat()
    if not stat.S_ISDIR(status.st_mode) or status.st_uid != os.getuid() or status.st_mode & 0o077:
        raise ValueError(f"{path} is not a folder that only this user can use")
    return path.resolve()


@contextmanager
def run_folder(work):
    for folder in work.glob("run-*"):
        if folder.is_symlink() or (folder / MARK).is_symlink() or not (folder / MARK).is_file():
            continue
        try:
            with (folder / MARK).open() as mark:
                fcntl.flock(mark, fcntl.LOCK_EX | fcntl.LOCK_NB)
                if mark.read() == str(folder):
                    shutil.rmtree(folder)
        except (FileNotFoundError, NotADirectoryError, BlockingIOError):
            continue
    with tempfile.TemporaryDirectory(dir=work, prefix="run-") as name:
        run = Path(name)
        with (run / MARK).open("x") as mark:
            fcntl.flock(mark, fcntl.LOCK_EX)
            mark.write(name)
            mark.flush()
            try:
                yield run
            finally:
                (run / MARK).unlink(missing_ok=True)


def stamp(path):
    status = path.lstat()
    return status.st_ino, status.st_ctime_ns, status.st_size, status.st_mode


def contents(root, *, repair=False):
    """Snapshot without following links, including files inside read-only folders made by a test."""
    def scan(folder):
        if repair and folder.stat().st_mode & 0o700 != 0o700:
            folder.chmod(folder.stat().st_mode | 0o700)
        rows, below = {}, []
        with os.scandir(folder) as entries:
            for entry in entries:
                if not repair and (entry.name == ".git" or folder == root and entry.name == ".worktrees"):
                    continue
                path = Path(entry.path)
                if entry.is_dir(follow_symlinks=False):
                    below.append(path)
                status = entry.stat(follow_symlinks=False)
                rows[path] = status.st_ino, status.st_ctime_ns, status.st_size, status.st_mode
        return rows, below

    found, level = {}, [root]
    # A folder comes before all that is in it. The calls wait far more than they compute.
    with ThreadPoolExecutor(max_workers=8) as pool:
        while level:
            scans = list(pool.map(scan, level))
            level = [path for _, below in scans for path in below]
            for rows, _ in scans:
                found.update(rows)
    return found


class Workspace:
    """Keep unchanged files at their original paths and restore everything a previous invocation touched."""

    def __init__(self, run, original):
        self.root = run / "test"
        self.folder = self.root / "build"
        self.original = original
        if self.root.exists():
            shutil.rmtree(self.root)
        (original / "home").mkdir(exist_ok=True)
        (original / "tmp").mkdir(exist_ok=True)
        clone(original, self.root)
        self.expected = contents(self.root, repair=True)
        self.overlay = {}
        home, temporary = self.root / "home", self.root / "tmp"
        self.environment = dict(os.environ, HOME=str(home), USERPROFILE=str(home), DOTNET_CLI_HOME=str(home),
                                XDG_CACHE_HOME=str(home / ".cache"), XDG_CONFIG_HOME=str(home / ".config"),
                                XDG_DATA_HOME=str(home / ".local/share"), TMPDIR=str(temporary), TEMP=str(temporary),
                                TMP=str(temporary), PWD=str(self.folder))

    def reset(self, files):
        overlay = {self.folder / name: Path(source) for name, source in files.items()}
        if self.root.is_symlink() or not self.root.is_dir():
            self.root.unlink(missing_ok=True)
            self.root.mkdir()
        current = contents(self.root, repair=True)
        for path, state in reversed(list(current.items())):
            original = self.expected.get(path)
            if original is None or stat.S_IFMT(state[3]) != stat.S_IFMT(original[3]):
                if stat.S_ISDIR(state[3]):
                    path.rmdir()
                else:
                    path.unlink()
                del current[path]
        for path, original in self.expected.items():
            if current.get(path) == original and self.overlay.get(path) == overlay.get(path):
                continue
            if stat.S_ISDIR(original[3]):
                path.mkdir(exist_ok=True)
                if path.stat().st_mode != original[3]:
                    path.chmod(original[3])
            else:
                source = overlay.get(path, self.original / path.relative_to(self.root))
                path.unlink(missing_ok=True)
                shutil.copy2(source, path, follow_symlinks=False)
            self.expected[path] = stamp(path)
        self.overlay = overlay
