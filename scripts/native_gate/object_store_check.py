"""Let Apple's cache prove on this host that it gives equal objects to two folders and misses whatever changed."""

import contextlib
import os
from pathlib import Path
import subprocess

from .children import AT_ONCE, end_groups
from .object_store import LAUNCHER, SOCKET, StoreUnusable, answers

HIT, MISS = "compile job cache hit", "compile job cache miss"
FILES = {
    "native/made.hpp": "#include <stdint.h>\ninline int32_t made() { return 1; }\n",
    "native/value.hpp": "#pragma once\n#define VALUE 1\n",
    "native/unit.cpp": '#include "value.hpp"\n#ifndef SHIFT\n#define SHIFT 0\n#endif\n'
                       'const char* place() { return __FILE__; }\nint unit(int32_t base) { return base * made() + VALUE + SHIFT; }\n',
    "native/out/build/cmake_pch.hxx": '#include "../../made.hpp"\n',
    "native/out/build/cmake_pch.hxx.cxx": "\n"}


class _Folder:
    """One small checkout with a precompiled header of its own."""

    def __init__(self, store, root):
        self.store, self.root = store, root
        self.build = root / "native/out/build"
        for name, text in FILES.items():
            (root / name).parent.mkdir(parents=True, exist_ok=True)
            (root / name).write_text(text, encoding="utf-8")

    def launcher(self, objects):
        return [str(LAUNCHER), str(objects), str(self.store.tools), self.store.sdk, str(self.build), str(self.root / "native")]

    @staticmethod
    def command(output, *arguments):
        return ["/usr/bin/c++", "-std=c++20", "-g", "-o", str(output), *arguments]

    def _run(self, objects, scan, output, *arguments):
        command = [*self.launcher(objects), *self.command(output, *arguments)]
        result = subprocess.run(command, cwd=self.build, env={**os.environ, **scan}, capture_output=True, text=True, timeout=120)
        said = result.stdout + result.stderr
        verdict = next((verdict for verdict in (HIT, MISS) if verdict in said), None)
        if result.returncode or verdict is None:
            raise StoreUnusable(f"a compile of its check failed. {said.strip()[-300:]}")
        return verdict

    def compile(self, objects, scan, *extra):
        """Compile the header and the source that reads it, and return the source's verdict, its object and what it read."""
        self._run(objects, scan, *self.header(*extra))
        return self.source(objects, scan, *extra)

    def header(self, *extra):
        header = self.build / "cmake_pch.hxx"
        return (f"{header}.pch", "-Xclang", "-emit-pch", "-Xclang", "-include", "-Xclang", str(header),
                "-x", "c++-header", *extra, "-c", f"{header}.cxx")

    def source(self, objects, scan, *extra):
        header, output, read = self.build / "cmake_pch.hxx", self.build / "unit.o", self.build / "unit.d"
        verdict = self._run(objects, scan, output, "-Xclang", "-include-pch", "-Xclang", f"{header}.pch", "-Xclang", "-include",
                            "-Xclang", str(header), "-MD", "-MT", "unit.o", "-MF", str(read), *extra,
                            "-c", str(self.root / "native/unit.cpp"))
        names = read.read_text(encoding="utf-8").replace("\\\n", " ").split()[1:]
        return verdict, output.read_bytes(), [os.path.normpath(self.build / name) for name in names]

    def change(self, name, old, new):
        """Another content of the same size that keeps the time of the file."""
        path = self.root / name
        before = path.stat()
        path.write_text(path.read_text(encoding="utf-8").replace(old, new), encoding="utf-8")
        os.utime(path, ns=(before.st_atime_ns, before.st_mtime_ns))


@contextlib.contextmanager
def _daemon(store, socket, objects):
    process = subprocess.Popen(store.daemon_command(socket, objects), stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                               stderr=subprocess.DEVNULL, start_new_session=True)
    try:
        if not answers(socket, process):
            raise StoreUnusable("its scan daemon does not start")
        yield {SOCKET: str(socket)}
    finally:
        end_groups([process.pid], AT_ONCE, process.poll)
        process.wait()


def _expect(what, holds):
    if not holds:
        raise StoreUnusable(f"its check failed. {what}")


def check(store, scratch):
    """Raise StoreUnusable unless the cache of this toolchain holds what the gate relies on."""
    scratch = Path(os.path.realpath(scratch)) / "store-check"
    objects, other = scratch / "objects", scratch / "other"
    first, second = (_Folder(store, scratch / name) for name in ("first", "second"))
    daemons = iter(range(100))

    def compiled(folder, *extra, into=objects):
        with _daemon(store, scratch / f"s{next(daemons)}", into) as scan:
            return folder.compile(into, scan, *extra)

    with _daemon(store, scratch / "old", objects) as old:
        filled = first.compile(objects, old)
        taken, fresh = compiled(second), compiled(second, into=other)
        _expect("A second folder does not get the object of the first one", (filled[0], taken[0], fresh[0]) == (MISS, HIT, MISS))
        _expect("The objects of two folders differ", filled[1] == taken[1] == fresh[1])
        _expect("An object names the folder it was compiled in", str(scratch).encode() not in taken[1])
        _expect("An object from the store names other files than its own", taken[2] == fresh[2] and
                all(str(first.root) not in name for name in taken[2]))
        for flag in ("-O2", "-DSHIFT=1"):
            _expect(f"The store does not notice {flag}", compiled(second, flag)[0] == MISS)
        second.change("native/value.hpp", "1", "2")
        changed = compiled(second)
        _expect("The store does not notice a changed header", changed[0] == MISS and changed[1] != taken[1])
        second.change("native/value.hpp", "2", "1")
        second.change("native/made.hpp", "1", "2")
        behind = compiled(second)
        _expect("The store does not notice a change behind a precompiled header", behind[0] == MISS and behind[1] != taken[1])
