"""Fingerprint the Visual C++ tools, whose cl.exe only starts the libraries that compile."""

import hashlib
import os
from pathlib import Path
import re
import shutil

from native_source import NATIVE
from native_stage import sha256


class MsvcToolchain:
    def __init__(self):
        compiler = shutil.which("cl.exe")
        if not compiler:
            raise ValueError("There is no cl.exe, so this is not the Visual Studio developer shell")
        self.compiler = Path(compiler).resolve()
        # A new toolset can move work into another library, so each program and library beside cl.exe counts.
        parts = sorted(path for path in self.compiler.parent.iterdir() if path.suffix.lower() in (".exe", ".dll"))
        # cl writes every folder of these variables into the object, used or not, and ccache does not look at them.
        folders = (f"{name}={os.environ.get(name, '')}" for name in ("INCLUDE", "EXTERNAL_INCLUDE"))
        # Every path in an object starts with the folder of the checkout, so another drive shares no key with this one.
        facts = "\0".join((*(f"{path.name} {sha256(path)}" for path in parts), *folders, str(NATIVE.parent)))
        self.digest = hashlib.sha256(facts.encode()).hexdigest()

    def verify_compilers(self, cache):
        for language, value in re.findall(r"^CMAKE_(C|CXX)_COMPILER:\w+=(.+)$", cache, re.M):
            if Path(value).resolve() != self.compiler:
                raise ValueError(f"CMake selected a different {language} compiler than the object cache fingerprint: {value}")
