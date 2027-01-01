"""Fingerprint the compiler and SDK used by the Xcode stubs."""

import hashlib
import os
from pathlib import Path
import re
import subprocess

from native_stage import sha256

LANGUAGES = ("C", "CXX", "OBJC", "OBJCXX")


class MacToolchain:
    def __init__(self, *, require_sdk=False):
        sdk_root = os.environ.get("SDKROOT")
        sdk_option = [] if sdk_root else ["--sdk", "macosx"]

        def xcrun(*args):
            return subprocess.check_output(["xcrun", *sdk_option, *args], text=True).strip()

        sdk = Path(xcrun("--show-sdk-path")).resolve(strict=True)
        if require_sdk and sdk_root and (not Path(sdk_root).is_absolute() or Path(sdk_root).resolve() != sdk):
            raise ValueError("SDKROOT does not match the SDK reported by xcrun")
        clang, cxx = (Path(xcrun("--find", name)) for name in ("clang", "clang++"))
        self.drivers = (clang.resolve(), cxx.resolve())
        compiler = subprocess.check_output([clang, "--version"], text=True).splitlines()[0]
        sdk_build = xcrun("--show-sdk-build-version")
        components = [sha256(clang), sha256(cxx), sdk_build, sha256(sdk / "SDKSettings.json")]
        digest = hashlib.sha256("\0".join(components).encode()).hexdigest()
        self.record = {"digest": digest, "compiler": compiler, "sdk": f"{sdk.name} ({sdk_build})"}

    def verify_compilers(self, cache):
        for language, value in re.findall(r"^CMAKE_(C|CXX|OBJC|OBJCXX)_COMPILER:\w+=(.+)$", cache, re.M):
            cxx = language.endswith("XX")
            stubs = ("c++", "clang++") if cxx else ("cc", "clang")
            if Path(value).resolve() != self.drivers[cxx] and value not in {f"/usr/bin/{stub}" for stub in stubs}:
                raise ValueError(f"CMake selected a different {language} compiler than the Mac cache fingerprint: {value}")


if __name__ == "__main__":
    print("digest=" + MacToolchain(require_sdk=True).record["digest"])
