"""Private scratch directories, including recovery of a run whose owner was killed."""

from contextlib import contextmanager
import fcntl
import os
from pathlib import Path
import shutil
import stat
import tempfile

from native_break_faults import ROOT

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
