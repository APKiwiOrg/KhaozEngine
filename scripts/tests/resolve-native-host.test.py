#!/usr/bin/env python3
"""Exercise the host stage resolver with owned native inputs and fake external tools."""

import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest

fixtures = runpy.run_path(str(Path(__file__).with_name("pack-stage-fixture.py")))
from native_stage import library_path, read_inventory, write_inventory

RID = "linux-x64"


class ResolveHostTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name).resolve()
        self.repo = self.temp / "repo"
        (self.repo / "scripts").mkdir(parents=True)
        fixtures["copy_validation"](self.repo)
        host_module = Path(__file__).resolve().parents[1] / "native_host_stage.py"
        if host_module.exists():
            shutil.copy2(host_module, self.repo / "scripts")
        self.install_fake_build()
        self.git("init", "-q")
        self.git("add", "native")
        self.git("commit", "-qm", "Native inputs")
        self.source = self.git("rev-parse", "HEAD:native")
        self.commit = self.git("rev-parse", "HEAD")
        self.stage = self.temp / "complete stage"
        fixtures["write_stage"](self.repo, self.stage)

        self.hosted = self.temp / "hosted"
        self.hosted.mkdir()
        self.part = self.hosted / ("khaoz-native-stage-" + RID)
        self.part.mkdir()
        for kind in ("lib", "symbols"):
            shutil.copytree(self.stage / kind / RID, self.part / kind / RID)
        write_inventory(self.part, {RID: read_inventory(self.stage)[RID]})
        shutil.copy2(self.stage / "inventory.json", self.hosted / "inventory.json")

        binary = self.temp / "bin"
        binary.mkdir()
        gh = binary / "gh"
        gh.write_text("""#!/bin/sh
set -eu
case "$*" in
    'run list '*)
        if [ "${FIXTURE_HOSTED:-}" = true ]; then
            printf '[{"databaseId":42,"createdAt":"2026-01-01T00:00:00Z","event":"push","headSha":"%s"}]\n' "$FIXTURE_COMMIT"
        else
            printf '[]\n'
        fi
        ;;
    'run download '*' --name khaoz-native-package --dir '*)
        for dest; do :; done
        cp "$FIXTURE_HOST/inventory.json" "$dest/"
        ;;
    'run download '*' --name khaoz-native-stage-linux-x64 --dir '*)
        for dest; do :; done
        cp -R "$FIXTURE_HOST/khaoz-native-stage-linux-x64/." "$dest/"
        ;;
    *) exit 2 ;;
esac
""")
        gh.chmod(0o755)
        self.env = {
            **os.environ,
            "CI": "",
            "GITHUB_ACTIONS": "",
            "PATH": f"{binary}{os.pathsep}{os.environ['PATH']}",
            "KHAOZ_NATIVE_STAGE": "",
            "XDG_CACHE_HOME": str(self.temp / "cache"),
            "FIXTURE_HOST": str(self.hosted),
            "FIXTURE_COMMIT": self.commit,
            "FIXTURE_LIB": str(self.stage / library_path(RID)),
        }
        self.binary = binary

    def install_fake_build(self):
        scripts = self.repo / "native/scripts"
        checker = scripts / "check-native-abi.py"
        checker.write_text("import sys\nif '--binary' in sys.argv:\n    sys.exit(0)\n" + checker.read_text())
        (scripts / "build-qualified.py").write_text("""import json, shutil, sys
from pathlib import Path
from native_source import source_identity
from native_stage import sha256
rid, preset, path, domains = sys.argv[1:5]
assert rid == 'linux-x64' and preset == rid and domains == '--domains=physics'
import os
if os.environ.get('FIXTURE_BUILD_REFUSED'):
    sys.exit(2)
build = Path(path)
build.mkdir(parents=True)
library = build / 'libkhaoz_native.so'
shutil.copyfile(os.environ['FIXTURE_LIB'], library)
receipt = dict(rid=rid, domains=['physics'], source=source_identity(),
               build_library_sha256=sha256(library))
(build / 'qualified-build.json').write_text(json.dumps(receipt))
""")

    def git(self, *args):
        return subprocess.check_output(
            ["git", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.test",
             "-c", "core.hooksPath=/dev/null", "-c", "commit.gpgSign=false", *args],
            cwd=self.repo, text=True,
        ).strip()

    def resolve(self, *args, code=0, rid=RID, **environment):
        result = subprocess.run(
            [sys.executable, "-B", "scripts/resolve-native-stage.py", "--host", "--rid", rid, *args],
            cwd=self.repo, text=True, capture_output=True, env={**self.env, **environment},
        )
        self.assertEqual(result.returncode, code, result.stderr)
        if code:
            self.assertEqual(result.stdout, "")
            return None
        return Path(result.stdout.strip())

    def toolchain(self):
        for name in ("cmake", "ninja", "c++"):
            path = self.binary / name
            path.write_text("#!/bin/sh\nexit 0\n")
            path.chmod(0o755)
        self.env.update(CXX=str(self.binary / "c++"))

    def test_explicit_stage_wins_over_cached_stage(self):
        cache = self.temp / "cache/khaozengine/native-stage" / self.source
        shutil.copytree(self.stage, cache)
        self.assertEqual(self.resolve(KHAOZ_NATIVE_STAGE=str(self.part)), self.part / "lib" / RID)

    def test_existing_full_stage_cache_supplies_host_rid(self):
        cache = self.temp / "cache/khaozengine/native-stage" / self.source
        shutil.copytree(self.stage, cache)
        self.assertEqual(self.resolve(), cache / "lib" / RID)

    def test_hosted_lookup_fills_host_cache_before_local_build(self):
        self.toolchain()
        path = self.resolve("--allow-local-build", FIXTURE_HOSTED="true")
        self.assertEqual(path / "libkhaoz_native.so", self.resolve() / "libkhaoz_native.so")
        self.assertEqual((path / "libkhaoz_native.so").read_bytes(), (self.stage / library_path(RID)).read_bytes())
        self.assertFalse((self.temp / "cache/khaozengine/native-host").exists())

    def test_local_fallback_after_hosted_miss_uses_separate_cache(self):
        self.toolchain()
        cache = self.temp / "cache/khaozengine/native-host" / self.source / RID
        self.assertEqual(self.resolve("--allow-local-build"), cache / "lib" / RID)
        self.assertEqual(self.resolve("--allow-local-build", FIXTURE_BUILD_REFUSED="1"), cache / "lib" / RID)
        self.resolve(code=22)

    def test_same_run_stage_requires_the_current_build_commit(self):
        path = self.part
        self.assertEqual(self.resolve("--same-run-stage", str(path)), path / "lib" / RID)
        self.git("commit", "--allow-empty", "-qm", "Managed-only change")
        self.assertEqual(self.resolve(KHAOZ_NATIVE_STAGE=str(path)), path / "lib" / RID)
        self.resolve("--same-run-stage", str(path), code=21)

    def test_invalid_explicit_stage_refuses_even_when_hosted_stage_exists(self):
        (self.part / library_path(RID)).write_bytes(b"altered")
        self.resolve(KHAOZ_NATIVE_STAGE=str(self.part), FIXTURE_HOSTED="true", code=21)

    def test_hosted_miss_has_no_local_fallback_without_opt_in(self):
        self.toolchain()
        self.resolve(code=22)

    def test_unsupported_rid(self):
        self.resolve(rid="linux-musl-x64", code=23)

    def test_missing_local_compiler(self):
        self.toolchain()
        self.resolve("--allow-local-build", CXX=str(self.binary / "missing"), code=24)

    def test_failed_local_qualification(self):
        self.toolchain()
        self.resolve("--allow-local-build", FIXTURE_BUILD_REFUSED="1", code=25)


if __name__ == "__main__":
    unittest.main()
