"""Select and fingerprint the compiler and SDK used by a qualified Mac build."""

import hashlib
import os
from pathlib import Path
import subprocess

from native_stage import sha256

LANGUAGE_DRIVERS = {"C": "clang", "CXX": "clang++", "OBJC": "clang", "OBJCXX": "clang++"}


class MacToolchain:
    def __init__(self):
        sdk_selector = os.environ.get("SDKROOT") or "macosx"

        def xcrun(*args):
            return subprocess.check_output(["xcrun", "--sdk", sdk_selector, *args], text=True).strip()

        self.sdk = Path(xcrun("--show-sdk-path")).resolve(strict=True)
        self.drivers = {name: Path(xcrun("--find", name)) for name in ("clang", "clang++")}
        compiler = subprocess.check_output([self.drivers["clang"], "--version"], text=True).splitlines()[0]
        sdk_build = xcrun("--show-sdk-build-version")
        components = [sha256(path) for path in self.drivers.values()]
        components.extend((sdk_build, sha256(self.sdk / "SDKSettings.json")))
        digest = hashlib.sha256("\0".join(components).encode()).hexdigest()
        self.record = {"digest": digest, "compiler": compiler, "sdk": f"{self.sdk.name} ({sdk_build})"}

    def configure(self):
        return [f"-DCMAKE_OSX_SYSROOT:PATH={self.sdk}",
                *(f"-DCMAKE_{language}_COMPILER:FILEPATH={self.drivers[name]}"
                  for language, name in LANGUAGE_DRIVERS.items())]
