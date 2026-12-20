"""Isolated SDK workspace shared by packed qualification consumers."""

import os
from pathlib import Path
import re
import subprocess

from packed_gpu_assets import require

ROOT = Path(__file__).resolve().parents[1]
SYSTEM_ENV = ("SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "COMSPEC", "OS", "PROCESSOR_ARCHITECTURE")


def process_env(keys):
    return {key: os.environ[key] for key in keys if key in os.environ}


def workspace(work, feed):
    require(not work.is_relative_to(ROOT) and not work.is_relative_to(feed),
            "WORKSPACE_PATH", path=str(work))
    work.mkdir(mode=0o700, parents=True, exist_ok=True)
    require(not any(work.iterdir()), "WORKSPACE_NOT_EMPTY", path=str(work))
    for name in ("sdk-home", "cache", "http-cache", "temp", "player-home", "player-cwd", "empty-path", "evidence"):
        (work / name).mkdir(mode=0o700)


def sdk_environment(work):
    home = str(work / "sdk-home")
    temporary = str(work / "temp")
    return {**process_env((*SYSTEM_ENV, "PATH", "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "LOCALAPPDATA",
                           "PATHEXT", "DEVELOPER_DIR", "SDKROOT", "LANG", "SSL_CERT_FILE", "SSL_CERT_DIR")),
            "HOME": home, "USERPROFILE": home, "APPDATA": home, "LOCALAPPDATA": home, "DOTNET_CLI_HOME": home,
            "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_CLI_USE_MSBUILD_SERVER": "0",
            "MSBUILDDISABLENODEREUSE": "1", "NUGET_PACKAGES": str(work / "cache"),
            "NUGET_HTTP_CACHE_PATH": str(work / "http-cache"), "NUGET_PLUGINS_CACHE_PATH": str(work / "temp"),
            "TMP": temporary, "TEMP": temporary, "TMPDIR": temporary}


def find_sdk(dotnet, version, work):
    if version is None:
        lines = subprocess.check_output([dotnet, "--list-sdks"], env=sdk_environment(work), text=True).splitlines()
        available = [line.split()[0] for line in lines if line.startswith("10.0.")]
        require(available, "SDK_VERSION", installed=lines)
        version = max(available, key=lambda item: tuple(map(int, item.split("."))))
    require(re.fullmatch(r"10\.0\.\d+", version), "SDK_VERSION", version=version)
    return version


def sdk_run(dotnet, args, project, work, phase):
    # The SDK adds its library-packs directory after NuGet.Config has cleared inherited sources.
    args = [*args, "-p:DisableImplicitLibraryPacksFolder=true"]
    log = work / "evidence" / f"{phase}.log"
    with log.open("w", encoding="utf-8") as output:
        output.write(subprocess.list2cmdline([str(dotnet), *map(str, args)]) + "\n")
        output.flush()
        result = subprocess.run([dotnet, *args], cwd=project.parent, env=sdk_environment(work),
                                stdout=output, stderr=subprocess.STDOUT, timeout=1800)
    require(result.returncode == 0, f"{phase.upper()}_EXIT", actual=result.returncode, log=str(log))
