"""Exercise trust and executable version checks for the shipping build tools."""

import hashlib
from pathlib import Path
import runpy
import tempfile
import unittest
from zipfile import ZipFile

INSTALL = runpy.run_path(str(Path(__file__).with_name("install-build-tools.py")))["install"]


def make_tool(directory, archive_name, programs):
    archive = directory / (archive_name + ".zip")
    with ZipFile(archive, "w") as package:
        for name, version in programs.items():
            package.writestr(name, f"#!/bin/sh\nprintf '%s\\n' '{version}'\n")
    return {"url": archive.as_uri(), "sha256": hashlib.sha256(archive.read_bytes()).hexdigest(), "bin": "."}


def recipe(directory, ninja_version="1.13.2"):
    return {"shipping": {"linux-x64": {
        "build_tools": {
            "cmake": make_tool(directory, "cmake", {
                "cmake": "cmake version 4.4.5",
                "ctest": "ctest version 4.4.5",
            }),
            "ninja": make_tool(directory, "ninja", {"ninja": ninja_version}),
        },
        "toolchain": {"cmake_version": "4.4.5", "generator_version": "1.13.2"},
    }}}


class NativeBuildToolsTests(unittest.TestCase):
    def test_returns_paths_to_the_verified_tools(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            output = root / "tools"
            tools = INSTALL(recipe(root), "linux-x64", output)
            self.assertEqual(tools, {"cmake": output / "cmake/cmake", "ctest": output / "cmake/ctest",
                                     "ninja": output / "ninja/ninja"})

    def test_archive_hash_mismatch_refuses_before_extraction(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            settings = recipe(root)
            settings["shipping"]["linux-x64"]["build_tools"]["cmake"]["sha256"] = "0" * 64
            output = root / "tools"
            with self.assertRaises(ValueError):
                INSTALL(settings, "linux-x64", output)
            self.assertEqual(list(output.iterdir()), [])

    def test_verified_archive_with_wrong_executable_version_refuses(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            with self.assertRaises(ValueError):
                INSTALL(recipe(root, ninja_version="1.12.1"), "linux-x64", root / "tools")


if __name__ == "__main__":
    unittest.main()
