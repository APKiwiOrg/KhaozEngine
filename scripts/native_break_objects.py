"""Say how the objects of a dev build are compiled, and link marks beside the ones that hold a fault."""

from importlib import import_module
from pathlib import Path
import subprocess
import sys

from native_break_faults import ROOT, ControlFailure
from native_break_runs import first_error

sys.path.insert(0, str(ROOT / "native/scripts"))
dev_sources = import_module("check-native-dev-sources")
include_guard = dev_sources.include_guard

MARKS = ("LOADED", "ENDED", "REACHED")
# scripts/native_gate/object_store.cmake writes it.
LAUNCHER_RECORD = "khaoz-object-launcher.txt"
MARK_SOURCE = """#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>
static void mark(const char* name) {
    const char* path = getenv(name);
    char file[4096];
    if (!path || snprintf(file, sizeof(file), "%s.%d", path, (int)getpid()) >= (int)sizeof(file))
        return;
    const int made = creat(file, 0600);
    if (made >= 0)
        close(made);
}
static __attribute__((constructor)) void loaded(void) { mark("KHAOZ_NATIVE_BREAK_LOADED"); }
static __attribute__((destructor)) void ended(void) { mark("KHAOZ_NATIVE_BREAK_ENDED"); }
"""


def is_header(entry):
    return Path(entry["file"]).name in dev_sources.CMAKE_PCH_HEADERS


def header_of(entry):
    """Return the precompiled header that the command reads, or None."""
    arguments = include_guard.compile_arguments(entry, windows=False)
    if "-include-pch" not in arguments:
        return None
    return (Path(entry["directory"]) / arguments[arguments.index("-include-pch") + 2]).resolve()


def launcher(folder):
    """What starts each compile of a build folder that takes objects from a store, or nothing."""
    record = folder / LAUNCHER_RECORD
    return record.read_text(encoding="utf-8").splitlines() if record.is_file() else []


def own_command(entry, *, header=True):
    """Return the compiler and the options of the command, without the precompiled header if it is not wanted."""
    if not header:
        entry, _ = dev_sources.without_pch(entry)
    return [include_guard.compile_arguments(entry, windows=False)[0], *include_guard.own_options(entry)]


class Marks:
    """Tell that a process loaded an image with a changed object and that it ended normally.

    They are an object of their own, so that a changed object has the bytes that the dev build would give it.
    """

    def __init__(self, folder):
        self.folder = folder
        self.made = {}

    def beside(self, entry):
        """Return the marks compiled like the object, so that they fit the image it goes into."""
        command, suffix = own_command(entry, header=False), Path(entry["file"]).suffix
        key = suffix, *command
        if key not in self.made:
            self.folder.mkdir(exist_ok=True)
            source = self.folder / f"marks{suffix}"
            source.write_text(MARK_SOURCE, encoding="utf-8")
            output = self.folder / f"{len(self.made)}.o"
            self.run([*command, "-w", "-c", "-o", str(output), str(source)], entry)
            self.made[key] = output
        return self.made[key]

    def inside(self, entry, changed, joined):
        """Write the object with the marks in it. A program takes only the objects it needs from an archive."""
        joined.parent.mkdir(parents=True, exist_ok=True)
        options = [option for option in own_command(entry, header=False) if not option.startswith("-fsanitize")]
        # Without this option Apple's linker makes every hidden function of the object local to it.
        hidden = ["-Wl,-keep_private_externs"] if sys.platform == "darwin" else []
        self.run([*options, "-Qunused-arguments", "-r", "-nostdlib", *hidden, "-o", str(joined),
                  str(self.beside(entry)), str(changed)], entry)
        return joined

    @staticmethod
    def run(command, entry):
        """Run a step of the tool itself, whose failure says nothing about a fault."""
        result = subprocess.run(command, cwd=entry["directory"], stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                text=True)
        if result.returncode != 0:
            raise ControlFailure(f"the marks for {entry['file']} do not build. {first_error(result.stdout)}")
