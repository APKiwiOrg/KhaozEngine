#!/usr/bin/env python3
"""Build the branch's Windows library, or compile and run the native branch check."""

import argparse
import os
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
NATIVE = ROOT / "native"
sys.path.insert(0, str(NATIVE / "scripts"))
from native_build_recipe import read_recipe
from native_build_tools import install

RID = "win-x64"
COMPILE_ERROR = re.compile(
    r"^\s*((?:[A-Za-z]:)?[^\r\n]+?(?:\(\d+(?:,\d+)?\)|:\d+(?::\d+)?))\s*:\s*(?:fatal )?error\b"
)


def compile_errors(lines, build, root=ROOT):
    snapshot = str(build / "source")
    return list(dict.fromkeys(line.strip().replace(snapshot, str(root)) for line in lines if COMPILE_ERROR.match(line)))


def build_library(recipe, tools, build, domains, archives, mode):
    target = recipe["shipping"][RID]
    scope = {"stage": "library", "native": "without-worlddata", "worlddata": "all"}[mode]
    command = [
        "pwsh", "-NoProfile", "-File", str(ROOT / "scripts/build-native-host-windows.ps1"),
        sys.executable, str(NATIVE / "scripts/build-qualified.py"), RID, target["preset"], str(build),
        domains, str(tools["cmake"]), str(tools["ninja"]), str(archives),
        target["msvc_component"], target["msvc_arch"], target["msvc_toolset"], scope,
    ]
    lines = []
    with subprocess.Popen(command, text=True, encoding="utf-8", errors="replace",
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as process:
        for line in process.stdout:
            print(line, end="", flush=True)
            if COMPILE_ERROR.match(line):
                lines.append(line)
        status = process.wait()
    if status and (errors := compile_errors(lines, build)):
        with Path(os.environ["GITHUB_STEP_SUMMARY"]).open("a", encoding="utf-8") as summary:
            summary.write("\n## Windows compile errors\n\n" + "".join(f"    {line}\n" for line in errors))
    return status


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("stage", "native", "worlddata"))
    args = parser.parse_args()
    os.chdir(ROOT)
    temp = Path(os.environ["RUNNER_TEMP"])
    build = NATIVE / "out/build/windows-x64"
    archives = temp / "native-build-tool-archives"
    recipe = read_recipe()
    tools = install(recipe, RID, temp / "native-build-tools", archive_cache=archives)
    domains = "worlddata" if args.mode == "worlddata" else subprocess.check_output(
        [sys.executable, "-B", "native/scripts/check-native-abi.py", "--list-domains"], text=True).strip()
    if status := build_library(recipe, tools, build, domains, archives, args.mode):
        return status
    if args.mode == "stage":
        bash = Path(os.environ["ProgramFiles"]) / "Git/bin/bash.exe"
        subprocess.run([bash, "native/scripts/stage-library.sh", str(build.relative_to(ROOT).as_posix()),
                        RID, (temp / "native-stage").as_posix(), "Windows branch check"],
                       env={**os.environ, "KhaozNativePython": "python"}, check=True)
        return 0
    results = temp / "ctest.xml"
    subprocess.run([tools["ctest"], "-LE", "gpu-driver", "-j", "4", "--test-dir", build,
                    "--no-tests=error", "--output-junit", results],
                   env={**os.environ, "KE_SAVE_KILLS": "1", "KHAOZ_REPOSITORY_ROOT": str(ROOT)}, check=True)
    checks = [sys.executable, "-B", "native/scripts/check-required-tests.py", str(results)]
    coverage = ["--without-tests", "worlddata"] if args.mode == "native" else ["--require-save-kills"]
    subprocess.run([*checks, "--suite", "ctest", f"--domains={domains}", *coverage], check=True)
    if args.mode == "native":
        subprocess.run([*checks, "--suite", "ctest-gpu-abi"], check=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
