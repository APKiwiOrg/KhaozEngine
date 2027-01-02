"""Configure ccache for a qualified build and count its object hits."""

import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

from native_build_recipe import read_recipe
from native_build_tools import verify_version
from native_macos_toolchain import LANGUAGES
from native_msvc_toolchain import MsvcToolchain
from native_stage import sha256

# ccache leaves the names of the object and of the /Fd file out of its key, and an MSVC object holds both.
TARGET_NAMESPACE = "namespace=$<TARGET_PROPERTY:BINARY_DIR>/CMakeFiles/$<TARGET_PROPERTY:NAME>.dir"


def cache_files(folder):
    """The entries of a ccache folder. The path of each spells its key."""
    return sorted(path for path in folder.glob("[0-9a-f]/**/*") if path.is_file()
                  and re.fullmatch(r"[0-9a-f]{40}", "".join(path.relative_to(folder).parts)))


def mac_cache_digest(folder):
    files = cache_files(folder)
    if not files or any(not path.is_file() or path.resolve() != path.absolute() for path in files):
        raise ValueError("Mac object cache has missing or invalid entries")
    records = ((path.relative_to(folder).as_posix(), sha256(path)) for path in files)
    return hashlib.sha256("\0".join(f"{digest}  {path}" for path, digest in records).encode()).hexdigest()


def log_statistics(launcher, environment):
    """What ccache counted in the log that this environment names."""
    output = subprocess.check_output([launcher, "--print-log-stats"], env=environment, text=True)
    return dict(line.split("\t") for line in output.splitlines())


class QualifiedObjectCache:
    def __init__(self, build, snapshot, rid, objects, *, ccache, compile_all, mac_toolchain=None):
        specification = read_recipe(snapshot)["shipping"][rid]["build_tools"].get("ccache")
        if not specification:
            raise ValueError(f"No qualified object cache is configured for {rid}")
        executable = ccache or shutil.which("ccache")
        if not executable:
            raise ValueError("Install the recipe ccache before building with --objects")
        self.launcher = Path(executable).absolute()
        self.stats = build / "ccache-stats.log"
        self.compile_all = compile_all
        self.languages = LANGUAGES if mac_toolchain else ("C", "CXX")
        self.msvc = MsvcToolchain() if rid == "win-x64" else None
        self.setting = f"{self.launcher.as_posix()};{TARGET_NAMESPACE}" if self.msvc else str(self.launcher)
        objects = objects.resolve()
        if objects.is_relative_to(build) or build.is_relative_to(objects):
            raise ValueError("The object cache and the qualified build must use separate directories")
        objects.mkdir(parents=True, exist_ok=True)
        verify_version(self.launcher, f"ccache version {specification['version']}")
        prefix = snapshot / "scripts/preprocess-gcc-for-cache.py"
        self.environment = {key: value for key, value in os.environ.items()
                            if not key.startswith("CCACHE_") and key != "CCC_OVERRIDE_OPTIONS"}
        self.environment.update(
            PATH=os.pathsep.join((str(prefix.parent), str(Path(sys.executable).parent),
                                  os.environ.get("PATH", os.defpath))),
            # This file does not exist. On Windows ccache asks NUL for a size and does not check the answer.
            CCACHE_CONFIGPATH=str(build / "ccache.conf"), CCACHE_DIR=str(objects), CCACHE_COMPILERCHECK="content",
            CCACHE_NODIRECT="1", CCACHE_STATSLOG=str(self.stats), CCACHE_PREFIX_CPP=prefix.name,
        )
        if mac_toolchain:
            self.environment.update(CCACHE_COMPILERCHECK="string:" + mac_toolchain.record["digest"],
                                    CCACHE_EXTRAFILES=str(prefix), CCACHE_SLOPPINESS="pch_defines,time_macros")
        if self.msvc:
            self.use_msvc(snapshot / "scripts/preprocess-cl-for-cache.py")
        if compile_all:
            self.environment.update(CCACHE_RECACHE="1", CCACHE_COMPRESSLEVEL="9")

    def use_msvc(self, prefix):
        command = (Path(sys.executable).name, "-I", "-S", "-B", str(prefix))
        if any(" " in word for word in command):
            raise ValueError(f"ccache splits its preprocessor command at spaces: {prefix}")
        self.environment.update(CCACHE_COMPILERCHECK="string:" + self.msvc.digest, CCACHE_EXTRAFILES=str(prefix),
                                CCACHE_PREFIX_CPP=" ".join(command))

    def configure(self):
        kind = "STRING" if self.msvc else "FILEPATH"
        return [f"-DCMAKE_{language}_COMPILER_LAUNCHER:{kind}={self.setting}" for language in self.languages]

    def object_counts(self):
        if not self.stats.is_file():
            raise ValueError("ccache did not record per-build statistics")
        counts = log_statistics(self.launcher, self.environment)
        results = (f"{count} {name}" for name, count in counts.items() if count != "0" and not name.startswith(("max_", "stats_")))
        print("ccache counted", ", ".join(results) or "nothing")
        direct = int(counts["direct_cache_hit"])
        preprocessed = int(counts["preprocessed_cache_hit"])
        if direct != 0 or preprocessed < 0 or (self.compile_all and preprocessed != 0):
            raise ValueError("ccache statistics violate the qualified object reuse policy")
        # ccache counts a compile under CCACHE_RECACHE as a recache, not as a miss.
        return preprocessed, int(counts["cache_miss"]) + int(counts["recache"])


if __name__ == "__main__":
    folder = Path(sys.argv[1]).resolve()
    if len(sys.argv) == 3:
        cutoff = Path(sys.argv[2]).stat().st_mtime_ns
        used = {path for path in cache_files(folder) if path.stat().st_mtime_ns > cutoff}
        if not used:
            sys.exit("The Mac build left no cache objects to upload")
        for path in folder.rglob("*"):
            if path.is_file() and path not in used:
                path.unlink()
    elif (folder / "cache.sha256").read_text() != mac_cache_digest(folder):
        sys.exit("Mac object cache digest differs from the promoted archive")
