"""Find the objects of a finished dev build that may not be what their commands give now, which Ninja cannot tell."""

import functools
from importlib import import_module
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess

from native_break_faults import ROOT
from native_break_objects import own_command

dependencies = import_module("preprocess-gcc-for-cache").dependencies

# Clang takes include folders and options from these.
CLANG_VARIABLES = re.compile(r"CPATH|(C|CPLUS|OBJC|OBJCPLUS)_INCLUDE_PATH|CCC_OVERRIDE_OPTIONS|CLANG_NO_DEFAULT_CONFIG"
                             r"|SOURCE_DATE_EPOCH|RC_DEBUG_\w+")
# And from these when the command does not have the option.
STANDS_FOR = {"SDKROOT": "-isysroot", "MACOSX_DEPLOYMENT_TARGET": ("-mmacosx-version-min=", "-mmacos-version-min=")}


def require_environment(entries, environment):
    """Refuse a variable that changes what the commands give and that none of them shows."""
    commands = [own_command(entry) for entry in entries]
    unnamed = {name for name, option in STANDS_FOR.items()
               if not all(any(word.startswith(option) for word in command) for command in commands)}
    if found := [name for name, value in environment.items()
                 if value and (CLANG_VARIABLES.fullmatch(name) or name in unnamed)]:
        raise ValueError(f"Clang reads {', '.join(sorted(found))}, which no command of the dev build shows. Unset it")


def samples(entries, paths):
    """Return the smallest object of each kind of command, since another compiler changes all of a kind."""
    kinds = {}
    for path in paths:
        kinds.setdefault((Path(entries[path]["file"]).suffix, *own_command(entries[path])), []).append(path)
    return {min(kind, key=lambda path: (path.stat().st_size, path)) for kind in kinds.values()}


@functools.cache
def compiler_files(name):
    """Return the file that a command starts and the compiler behind it, which is another one for Apple's c++."""
    behind = subprocess.run([name, "-print-prog-name=clang"], capture_output=True, text=True).stdout.strip()
    return {Path(path) for path in (shutil.which(name), behind) if path and os.path.isabs(path)}


def files_behind(build, path):
    return build.readers.get(path, set()) | compiler_files(own_command(build.entries[path])[0])


def last_change(path, known):
    """Return when the path began to lead to its present text: the last change of the file or of a link on the way.

    A file that is moved in or copied keeps the time that Ninja goes by, but not this one.
    """
    if path not in known:
        status = path.lstat()
        # A folder changes with every file that is added to it.
        times = [0 if stat.S_ISDIR(status.st_mode) else status.st_ctime_ns]
        if path != path.parent:
            times.append(last_change(path.parent, known))
        if stat.S_ISLNK(status.st_mode):
            times.append(last_change(path.parent / path.readlink(), known))
        known[path] = max(times)
    return known[path]


def last_changes(build, paths):
    """Map the files behind these objects to their last changes."""
    known = {}
    return {file: last_change(file, known) for file in set().union(*(files_behind(build, path) for path in paths))}


def later_files(build, paths):
    """Map each object to the files behind it that changed after it was made."""
    changes = last_changes(build, paths)
    late = {}
    for path in paths:
        made = path.stat().st_mtime_ns
        if files := sorted(file for file in files_behind(build, path) if changes[file] > made):
            late[path] = files
    return late


def require_unchanged(build, paths, before):
    """Refuse a change since then, which would be in one side of a fault and not in the other."""
    now = last_changes(build, paths)
    if changed := sorted(file for file in now if now[file] != before[file]):
        raise ValueError(f"{changed[0]} changed while the faults compiled")


def advice(build, path):
    """Say how a dev build with such an object comes right again."""
    late = later_files(build, [path]).get(path, [])
    outside = [file for file in late if not file.is_relative_to(ROOT)]
    since = f"Changed since then: {', '.join(map(str, (outside or late)[:3]))}. " if late else ""
    if late and not outside:
        return f"{since}scripts/native-gate.py builds what reads it again, and so does a dev build after a touch"
    return f"{since}Clean the dev build and finish it again"


@functools.cache
def place_of(directory, name):
    return Path(os.path.normpath(os.path.join(directory, name)))


def files_read(record, directory):
    """Return the files that a compiler has just named in its dependency file."""
    return {place_of(directory, str(path)) for path in dependencies(record)}
