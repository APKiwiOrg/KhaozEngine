"""The folder outside the tree where runs keep their faulted sources and builds, and what a run may delete there."""

from contextlib import contextmanager
import fcntl
import os
import shutil
import stat

from native_break_faults import ROOT

MARK = ".made-by-native-break"
GATE = ".native-break.lock"
# What the runs of one list share beside their own folders.
SHARED = ("guarded", "guarded.json", "guarded.draft", "guarded.lock")


class Lock:
    """A file lock that ends with its process, however that ends."""

    def __init__(self, path, *, shared=False, wait=True):
        self.file = path.open("a")
        self.held = True
        try:
            fcntl.flock(self.file, (fcntl.LOCK_SH if shared else fcntl.LOCK_EX) | (0 if wait else fcntl.LOCK_NB))
        except BlockingIOError:
            self.held = False

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.file.close()


def private_folder(path):
    if path.resolve().is_relative_to(ROOT):
        raise ValueError(f"{path} is inside the tree")
    path.mkdir(mode=0o700, exist_ok=True)
    status = path.lstat()
    if not stat.S_ISDIR(status.st_mode) or status.st_uid != os.getuid() or status.st_mode & 0o077:
        raise ValueError(f"{path} is not a folder that only this user can use")
    return path.resolve()


def mark_of(folder):
    return f"native-break.py made this folder and deletes it again.\n{folder}\n"


def made_here(folder):
    """Tell whether a run made the folder. Its mark names the folder, so that a copy of it is not taken for one."""
    mark = folder / MARK
    return not folder.is_symlink() and mark.is_file() and mark.read_text(errors="replace") == mark_of(folder)


def make(folder):
    try:
        folder.mkdir(mode=0o700)
    except FileExistsError:
        raise ValueError(f"{folder} exists and no run of this tool made it. Move it or give another --work") from None
    (folder / MARK).write_text(mark_of(folder))


def remove_ended_runs(folder):
    for run in folder.glob("run-*"):
        if made_here(run):
            with Lock(run / MARK, wait=False) as lock:
                if lock.held:
                    shutil.rmtree(run)


def remove_unused(folder):
    """Remove what the runs of another list have left, unless one still runs. Files of anyone else stay."""
    remove_ended_runs(folder)
    with Lock(folder / MARK, wait=False) as lock:
        if not lock.held:
            return
        for path in (folder / name for name in SHARED):
            if path.is_dir():
                shutil.rmtree(path)
            else:
                path.unlink(missing_ok=True)
        if [path.name for path in folder.iterdir()] == [MARK]:
            shutil.rmtree(folder)


@contextmanager
def run_folder(work, name):
    """Give this process a folder of its own beside what the runs of the same list share."""
    shared = work / name
    with Lock(work / GATE):
        for folder in work.iterdir():
            if folder != shared and made_here(folder):
                remove_unused(folder)
        if made_here(shared):
            remove_ended_runs(shared)
        else:
            make(shared)
        in_use = Lock(shared / MARK, shared=True)
        run = shared / f"run-{os.getpid()}"
        make(run)
        alive = Lock(run / MARK)
    with in_use, alive:
        try:
            yield run
        finally:
            shutil.rmtree(run, ignore_errors=True)
