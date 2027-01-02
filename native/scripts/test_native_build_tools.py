"""Exercise downloads, archive trust and version checks for the shipping build tools."""

from contextlib import redirect_stderr, redirect_stdout
import hashlib
from http.client import IncompleteRead
from io import BytesIO, StringIO
from pathlib import Path
import runpy
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import urlopen
from urllib.response import addinfourl
from zipfile import ZipFile

import native_build_tools


ASSET_URL = "https://github.com/example/tools/releases/download/v1/tool.zip"
REDIRECT_URL = "https://release-assets.githubusercontent.com/example/tool.zip"


def unexpected_sleep(seconds):
    raise AssertionError(f"Unexpected download retry after {seconds} seconds")


def open_fixture(url, *, timeout):
    if urlsplit(url).scheme != "file":
        raise AssertionError(f"Unexpected network request for {url}")
    return urlopen(url, timeout=timeout)


def unexpected_download(url, *, timeout):
    raise AssertionError(f"Unexpected download for {url}")


class BrokenBody(BytesIO):
    """A chunked body that ends in the middle of a chunk."""

    def read(self, *_):
        raise IncompleteRead(b"half", 4)


def make_tool(directory, filename, programs):
    archive = directory / filename
    scripts = {name: f"#!/bin/sh\nprintf '%s\\n' '{version}'\n".encode() for name, version in programs.items()}
    if archive.suffix == ".zip":
        with ZipFile(archive, "w") as package:
            for name, script in scripts.items():
                package.writestr(name, script)
    else:
        with tarfile.open(archive, "w:xz" if archive.suffix == ".xz" else "w:gz") as package:
            for name, script in scripts.items():
                entry = tarfile.TarInfo(name)
                entry.size = len(script)
                entry.mode = 0o755
                package.addfile(entry, BytesIO(script))
    return {"url": archive.as_uri(), "sha256": hashlib.sha256(archive.read_bytes()).hexdigest(), "bin": "."}


def recipe(directory, ninja_version="1.13.2"):
    return {"shipping": {"linux-x64": {
        "build_tools": {
            "cmake": make_tool(directory, "cmake.tar.gz", {
                "cmake": "cmake version 4.4.5",
                "ctest": "ctest version 4.4.5",
            }),
            "ninja": make_tool(directory, "ninja.zip", {"ninja": ninja_version}),
        },
        "toolchain": {"cmake_version": "4.4.5", "generator_version": "1.13.2"},
    }}}


class NativeVendorRefreshTests(unittest.TestCase):
    def test_core_math_pin_resolves_to_the_canonical_inria_commit_archive(self):
        module = runpy.run_path(str(Path(__file__).with_name("refresh-third-party.py")))
        commit = "e2e6db2d8dcbef1d586b0c7f10935822d0958d3e"
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            (root / "README.md").write_text(
                f"| core-math | git20261204 | https://gitlab.inria.fr/core-math/core-math "
                f"| {commit} | {commit} | MIT | `core-math/LICENSE` |\n", encoding="utf-8",
            )
            read_pins = module["read_pins"]
            with patch.dict(read_pins.__globals__, ROOT=root):
                self.assertEqual(read_pins(), {"core-math":
                    "https://gitlab.inria.fr/api/v4/projects/core-math%2Fcore-math/repository/"
                    f"archive.tar.gz?sha={commit}"})


class NativeBuildToolsTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(patch.object(native_build_tools, "urlopen", open_fixture))
        self.enterContext(patch.object(native_build_tools, "sleep", unexpected_sleep))

    def test_transient_download_failures_back_off_before_success(self):
        delays = []
        waits_at_attempt = []

        def open_asset(url, *, timeout):
            waits_at_attempt.append(len(delays))
            if len(waits_at_attempt) < 4:
                raise HTTPError(REDIRECT_URL, 618, "jwt:expired", None, None)
            return addinfourl(BytesIO(b"release bytes"), {}, REDIRECT_URL)

        self.enterContext(patch.object(native_build_tools, "urlopen", open_asset))
        self.enterContext(patch.object(native_build_tools, "sleep", delays.append))
        with tempfile.TemporaryDirectory() as scratch, redirect_stderr(StringIO()):
            archive = Path(scratch) / "tool.zip"
            native_build_tools.download(ASSET_URL, archive)
            self.assertEqual(archive.read_bytes(), b"release bytes")
        self.assertEqual(waits_at_attempt, [0, 1, 2, 3])
        self.assertEqual(len(delays), 3)
        self.assertTrue(0 < delays[0] < delays[1] < delays[2])

    def test_a_body_that_breaks_off_is_fetched_again(self):
        bodies, delays = iter((BrokenBody(), BytesIO(b"release bytes"))), []
        self.enterContext(patch.object(native_build_tools, "urlopen",
                                       lambda url, *, timeout: addinfourl(next(bodies), {}, REDIRECT_URL)))
        self.enterContext(patch.object(native_build_tools, "sleep", delays.append))
        with tempfile.TemporaryDirectory() as scratch, redirect_stderr(StringIO()):
            archive = Path(scratch) / "tool.zip"
            native_build_tools.download(ASSET_URL, archive)
            self.assertEqual(archive.read_bytes(), b"release bytes")
        self.assertEqual(len(delays), 1)

    def test_download_exhaustion_keeps_the_final_http_error(self):
        delays = []
        failures = iter([502, 503, 504, 618])

        def unavailable(url, *, timeout):
            raise HTTPError(REDIRECT_URL, next(failures), "unavailable", None, None)

        self.enterContext(patch.object(native_build_tools, "urlopen", unavailable))
        self.enterContext(patch.object(native_build_tools, "sleep", delays.append))
        with tempfile.TemporaryDirectory() as scratch, redirect_stderr(StringIO()):
            archive = Path(scratch) / "tool.zip"
            with self.assertRaises(HTTPError) as failure:
                native_build_tools.download(ASSET_URL, archive)
            self.assertEqual(failure.exception.code, 618)
            self.assertFalse(archive.exists())
        self.assertEqual(len(delays), 3)

    def test_body_read_failure_names_the_redirected_host(self):
        class FailingBody(BytesIO):
            def read(self, *args):
                raise TimeoutError()

        def redirected(url, *, timeout):
            return addinfourl(FailingBody(), {}, REDIRECT_URL)

        self.enterContext(patch.object(native_build_tools, "urlopen", redirected))
        self.enterContext(patch.object(native_build_tools, "sleep", lambda seconds: None))
        with tempfile.TemporaryDirectory() as scratch, redirect_stderr(StringIO()) as log:
            with self.assertRaises(TimeoutError):
                native_build_tools.download(ASSET_URL, Path(scratch) / "tool.zip")
        self.assertIn(urlsplit(REDIRECT_URL).hostname, log.getvalue())
        self.assertNotIn(urlsplit(ASSET_URL).hostname, log.getvalue())

    def test_returns_paths_to_the_verified_tools(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            output = root / "tools"
            tools = native_build_tools.install(recipe(root), "linux-x64", output)
            self.assertEqual(tools, {"cmake": output / "cmake/cmake", "ctest": output / "cmake/ctest",
                                     "ninja": output / "ninja/ninja"})

    def test_linux_installer_checks_the_recipe_ccache_version(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            settings = recipe(root)
            tools = settings["shipping"]["linux-x64"]["build_tools"]
            tools["ccache"] = {**make_tool(root, "ccache.tar.gz", {"ccache": "ccache version 4.14.4"}),
                               "version": "4.14.4"}
            installed = native_build_tools.install(settings, "linux-x64", root / "verified")
            self.assertTrue(installed["ccache"].is_file())
            tools["ccache"]["version"] = "4.14.3"
            with self.assertRaises(ValueError):
                native_build_tools.install(settings, "linux-x64", root / "other")

    def test_a_windows_build_goes_on_without_a_ccache_that_cannot_be_installed(self):
        with tempfile.TemporaryDirectory() as directory, redirect_stderr(StringIO()):
            root = Path(directory)
            ccache = {**make_tool(root, "ccache.tar.gz", {"ccache.exe": "ccache version 4.14.4"}), "version": "4.14.4"}
            settings = {"shipping": {"win-x64": {
                "build_tools": {
                    "cmake": make_tool(root, "cmake.tar.gz", {
                        "cmake.exe": "cmake version 4.4.5", "ctest.exe": "ctest version 4.4.5"}),
                    "ninja": make_tool(root, "ninja.tar.gz", {"ninja.exe": "1.13.2"}),
                },
                "toolchain": {"cmake_version": "4.4.5", "generator_version": "1.13.2"},
            }}}
            for number, (change, expected) in enumerate((({}, {"ccache"}), ({"version": "4.14.3"}, set()),
                                                         ({"sha256": "0" * 64}, set()))):
                settings["shipping"]["win-x64"]["build_tools"]["ccache"] = {**ccache, **change}
                with self.subTest(change):
                    tools = native_build_tools.install(settings, "win-x64", root / f"tools-{number}")
                    self.assertEqual({"cmake", "ctest", "ninja"} | expected, set(tools))

            def open_all_but_ccache(url, *, timeout):
                return addinfourl(BrokenBody(), {}, url) if "ccache" in url else open_fixture(url, timeout=timeout)

            with (patch.object(native_build_tools, "urlopen", open_all_but_ccache),
                  patch.object(native_build_tools, "sleep", lambda _: None)):
                self.assertNotIn("ccache", native_build_tools.install(settings, "win-x64", root / "tools-broken"))

    def test_archive_hash_mismatch_refuses_before_extraction(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            settings = recipe(root)
            settings["shipping"]["linux-x64"]["build_tools"]["cmake"]["sha256"] = "0" * 64
            output = root / "tools"
            with self.assertRaises(ValueError):
                native_build_tools.install(settings, "linux-x64", output)
            self.assertEqual(list(output.iterdir()), [])

    def test_verified_archive_with_wrong_executable_version_refuses(self):
        for cache_hit in (False, True):
            with self.subTest(cache_hit=cache_hit), tempfile.TemporaryDirectory() as scratch:
                root = Path(scratch)
                settings = recipe(root, ninja_version="1.12.1")
                cache = root if cache_hit else None
                opener = unexpected_download if cache_hit else open_fixture
                with patch.object(native_build_tools, "urlopen", opener), self.assertRaises(ValueError):
                    native_build_tools.install(settings, "linux-x64", root / "tools", archive_cache=cache)

    def test_cached_install_reports_tool_paths_without_downloading(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            settings = recipe(root)
            cache = root / "archive-cache"
            native_build_tools.install(settings, "linux-x64", root / "first-tools", archive_cache=cache)
            output = root / "second-tools"
            github_path = root / "github-path"
            original_path = root / "existing-bin"
            github_path.write_text(f"{original_path}\n", encoding="utf-8")
            args = ["install-build-tools.py", "linux-x64", str(output), "--archive-cache", str(cache),
                    "--github-path", str(github_path)]
            with patch("native_build_recipe.read_recipe", return_value=settings):
                main = runpy.run_path(str(Path(__file__).with_name("install-build-tools.py")))["main"]
            stdout = StringIO()
            with (patch.object(native_build_tools, "urlopen", unexpected_download),
                  patch.object(sys, "argv", args), redirect_stdout(stdout)):
                main()
            tools = dict(line.split("=", 1) for line in stdout.getvalue().splitlines())
            self.assertEqual(tools, {"cmake": str(output / "cmake/cmake"), "ctest": str(output / "cmake/ctest"),
                                     "ninja": str(output / "ninja/ninja")})
            self.assertEqual(github_path.read_text(encoding="utf-8").splitlines(),
                             [str(original_path), str(output / "cmake"), str(output / "ninja")])

    def test_worldmath_llvm_rejects_a_repackaged_install_with_the_same_compiler_version(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            builtins = "lib/clang/23/lib/windows/clang_rt.builtins-x86_64.lib"
            compiler = {"llvm/bin/clang-cl.exe": "clang version 23.1.7"}
            original = make_tool(root, "llvm.tar.xz", {**compiler, f"llvm/{builtins}": "pinned runtime"})
            specification = {**original, "bin": "llvm/bin", "builtins": builtins, "version": "23.1.7"}
            pinned = root / "pinned"
            clang, runtime = native_build_tools.install_worldmath_llvm(specification, pinned)
            self.assertEqual(clang, pinned / "llvm/bin/clang-cl.exe")
            self.assertEqual(runtime, pinned / "llvm" / builtins)

            replaced = make_tool(root, "repackaged.tar.xz", {**compiler, f"llvm/{builtins}": "different runtime"})
            refusal = root / "refusal"
            with self.assertRaises(ValueError):
                native_build_tools.install_worldmath_llvm({**specification, "url": replaced["url"]}, refusal)
            self.assertEqual(list(refusal.iterdir()), [])

    def test_mismatched_cached_archive_is_replaced(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            settings = recipe(root)
            cache = root / "archive-cache"
            cache.mkdir()
            make_tool(cache, "ninja.zip", {"ninja": "1.12.1"})
            tools = native_build_tools.install(settings, "linux-x64", root / "tools", archive_cache=cache)
            self.assertTrue(tools["ninja"].is_file())
            self.assertEqual((cache / "ninja.zip").read_bytes(), (root / "ninja.zip").read_bytes())


if __name__ == "__main__":
    unittest.main()
