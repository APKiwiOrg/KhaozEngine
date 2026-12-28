"""Folders for the shader cache of Metal, which cuts files short that other processes on the same folder may have mapped."""

import contextlib
import itertools
from pathlib import Path
import subprocess
import time

DAY = 24 * 60 * 60 * 10**9


def user_caches():
    """The folder that holds the caches of this user on a Mac."""
    result = subprocess.run(["getconf", "DARWIN_USER_CACHE_DIR"], check=True, capture_output=True, text=True)
    return Path(result.stdout.strip())


@contextlib.contextmanager
def shader_cache(caches):
    """Take the lowest free folder, yield the environment that selects it and give it back."""
    for number in itertools.count(1):
        folder = caches / f"khaozengine-gate-{number}"
        if mark := _take(folder):
            break
    yield {"DIRHELPER_USER_DIR_SUFFIX": folder.name}
    # An error or a kill leaves the mark for a day, since a command may still draw. A Mac that slept so long lets another step in.
    with contextlib.suppress(FileNotFoundError):
        mark.rename(folder / "free")


def _take(folder):
    """Mark a folder as used. When several processes want it, creating it or renaming its mark succeeds for one."""
    now = time.time_ns()
    mine = folder / f"used-{now}"
    with contextlib.suppress(FileExistsError):
        folder.mkdir(mode=0o700)
        mine.touch()
        return mine
    for mark in [folder / "free", *folder.glob("used-*")]:
        if mark.name == "free" or now - int(mark.name.removeprefix("used-")) > DAY:
            with contextlib.suppress(FileNotFoundError):
                return mark.rename(mine)
    return None
