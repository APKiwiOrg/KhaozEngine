"""Configure ccache for a qualified Linux build and count its object hits."""

import os
from pathlib import Path
import shutil
import subprocess
import sys

from native_build_recipe import read_recipe
from native_build_tools import verify_version


class QualifiedObjectCache:
    def __init__(self, build, snapshot, rid, objects, *, ccache, compile_all):
        specification = read_recipe(snapshot)["shipping"][rid]["build_tools"].get("ccache")
        if not specification:
            raise ValueError(f"No qualified object cache is configured for {rid}")
        executable = ccache or shutil.which("ccache")
        if not executable:
            raise ValueError("Install the recipe ccache before building with --objects")
        self.launcher = Path(executable).absolute()
        self.stats = build / "ccache-stats.log"
        self.compile_all = compile_all
        objects = objects.resolve()
        if objects.is_relative_to(build) or build.is_relative_to(objects):
            raise ValueError("The object cache and the qualified build must use separate directories")
        objects.mkdir(parents=True, exist_ok=True)
        verify_version(self.launcher, f"ccache version {specification['version']}")
        prefix = snapshot / "scripts/preprocess-gcc-for-cache.py"
        self.environment = {key: value for key, value in os.environ.items() if not key.startswith("CCACHE_")}
        self.environment.update(
            PATH=os.pathsep.join((str(prefix.parent), str(Path(sys.executable).parent),
                                  os.environ.get("PATH", os.defpath))),
            CCACHE_CONFIGPATH=os.devnull, CCACHE_DIR=str(objects), CCACHE_COMPILERCHECK="content",
            CCACHE_NODIRECT="1", CCACHE_STATSLOG=str(self.stats), CCACHE_PREFIX_CPP=prefix.name,
        )
        if compile_all:
            self.environment.update(CCACHE_RECACHE="1", CCACHE_COMPRESSLEVEL="9")

    def configure(self):
        return [f"-DCMAKE_{language}_COMPILER_LAUNCHER:FILEPATH={self.launcher}" for language in ("C", "CXX")]

    def reused_objects(self):
        if not self.stats.is_file():
            raise ValueError("ccache did not record per-build statistics")
        output = subprocess.check_output([self.launcher, "--print-log-stats"], env=self.environment, text=True)
        counts = dict(line.split("\t") for line in output.splitlines())
        direct = int(counts["direct_cache_hit"])
        preprocessed = int(counts["preprocessed_cache_hit"])
        if direct != 0 or preprocessed < 0 or (self.compile_all and preprocessed != 0):
            raise ValueError("ccache statistics violate the qualified object reuse policy")
        return preprocessed
