"""Start the bundled tests with the environment, time limit and log that one hardware run needs."""

from dataclasses import asdict
import json
import os
from pathlib import Path
import subprocess
import threading
import time
from typing import NamedTuple
from xml.sax.saxutils import escape

from vulkan_hardware_memory import RESERVE_MB, Tree
from vulkan_hardware_plan import ADAPTERS, CANDIDATE, Run

FRAMEWORK = "net10.0"
KEEP_DRIVER = "VK_LOADER_DISABLE_DYNAMIC_LIBRARY_UNLOADING"
WATCH_SECONDS = 0.25
SETTINGS = """<?xml version="1.0" encoding="utf-8"?>
<RunSettings>
  <RunConfiguration>
    <MaxCpuCount>1</MaxCpuCount>
    <TestSessionTimeout>{timeout}</TestSessionTimeout>
    <TestCaseFilter>{selection}</TestCaseFilter>
  </RunConfiguration>
  <xUnit><ParallelizeTestCollections>false</ParallelizeTestCollections></xUnit>
</RunSettings>
"""
# What the test process could inherit from the workflow and would change a result.
OWNED = ("KE_", "KHAOZ_", "Khaoz", "DOTNET_", "VK_LAYER_PATH", "VK_INSTANCE_LAYERS", "VK_LOADER_")


class Bundle:
    def __init__(self, root):
        self.root = Path(root).resolve()
        self.facts = json.loads((self.root / "bundle.json").read_text(encoding="utf-8"))
        self.windows = self.facts["system"] == "windows"
        self.source = self.root / "source"
        self.tools = self.root / "tools"
        self.evidence = self.root / "evidence"
        self.runs = [Run(**{**row, "systems": tuple(row["systems"])}) for row in self.facts["runs"]]

    @property
    def dotnet(self):
        return self.tools / "dotnet" / ("dotnet.exe" if self.windows else "dotnet")

    @property
    def system_loader(self):
        if self.windows:
            return Path(os.environ["SystemRoot"], "System32/vulkan-1.dll")
        return Path("/usr/lib/x86_64-linux-gnu/libvulkan.so.1")

    @property
    def loader(self):
        # Ubuntu 22.04 has a loader from 2022, which hides newer extensions such as the present fences.
        return self.system_loader if self.windows else self.tools / "loader/libvulkan.so.1"

    @property
    def loaders(self):
        return {"machine": self.system_loader, **({} if self.windows else {"archive": self.loader})}

    @property
    def pipelines(self):
        """Where each provider keeps the compiled pipelines of this pass."""
        return self.root / "pipelines"

    @property
    def layer(self):
        return self.tools / "layer/VkLayer_khronos_validation.json"

    @property
    def audit(self):
        return self.tools / self.facts["audit"]

    def tests(self, assembly):
        return self.source / assembly / "bin/Release" / FRAMEWORK / f"{assembly}.dll"

    def inventory(self, run):
        return self.root / "discovery" / f"{run.stage}-{run.name}.jsonl"


def environment(bundle, run, kind, folder=None, *, validation=True):
    env = {key: value for key, value in os.environ.items() if not key.startswith(OWNED)}
    env.update(DOTNET_ROOT=str(bundle.dotnet.parent), DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_MULTILEVEL_LOOKUP="0", VK_LAYER_PATH=str(bundle.layer.parent), KE_GPU_TESTS="1",
               KE_GRAPHICS_BACKEND="vulkan-native", KE_VULKAN_REQUIRED="1",
               KE_VULKAN_DEVICE=ADAPTERS[kind].device)
    env["PATH"] = os.pathsep.join([str(bundle.dotnet.parent), env.get("PATH", "")])
    if not bundle.windows:
        env["LD_LIBRARY_PATH"] = str(bundle.loader.parent)
        if run.kind in ("tests", "recheck") and not run.unloads:
            # The loader unloads a driver with its last instance. NVIDIA's needs static TLS for each new load, and glibc
            # has none left after about 27 of them.
            env[KEEP_DRIVER] = "1"
    if run.validation and validation:
        env["KE_VULKAN_VALIDATION"] = run.validation
    if run.cached:
        # Without a name the engine takes the user's data folder, and runs without a cache where that does not exist.
        env["KE_VULKAN_PIPELINE_CACHE"] = str(bundle.pipelines / run.provider)
    if run.assembly == CANDIDATE:
        env["KE_NATIVE_TESTS"] = "1"
    if run.loader == "fixture":
        env["KE_NATIVE_TESTS"] = "1"
        env["KHAOZ_NATIVE_VULKAN_LOADER"] = str(bundle.tools / "native/libkhaoz_gpu_wait_fixture.so")
        # The fixture passes this name to the native loader, which reads no device class.
        if not ADAPTERS[kind].name:
            del env["KE_VULKAN_DEVICE"]
        return env
    env.update(KE_VULKAN_TEST_PROVIDER=run.provider, KE_VULKAN_SUITE_SYSTEM_LOADER=str(bundle.loader),
               KE_VULKAN_SUITE_LOADER=str(bundle.audit), KHAOZ_NATIVE_VULKAN_LOADER=str(bundle.audit))
    if folder is not None:
        env.update(KE_VULKAN_SUITE_EVIDENCE=str(folder / "observations"), KE_GOLDEN_EVIDENCE_DIR=str(folder / "pictures"))
        (folder / "observations").mkdir(parents=True, exist_ok=True)
    if run.golden:
        env["KE_VULKAN_GOLDEN_REFERENCE"] = str(bundle.evidence / "goldens/grids")
        env["KE_GOLDEN_KEEP_PICTURES"] = "1"
        # The recorded grids are managed renderer references and the comparison measures the backend against them.
        env["KE_RENDERER"] = "managed"
    if run.golden == "record":
        env["KE_VULKAN_GOLDEN_RECORD"] = "1"
    return env


class Ending(NamedTuple):
    """How a process tree ended: finished, hung at its limit, or killed over memory."""

    how: str
    code: int
    peak_mb: int
    free_mb: int


def launch(command, env, log, seconds, *, cwd=None, show=lambda line: False, tree=Tree, reserve_mb=RESERVE_MB):
    """Run one process tree with a hard time limit, and stop it before the machine has less memory than the reserve."""
    log.parent.mkdir(parents=True, exist_ok=True)
    process = subprocess.Popen([str(part) for part in command], env=env, cwd=cwd, stdin=subprocess.DEVNULL,
                               stdout=subprocess.PIPE, stderr=subprocess.STDOUT, start_new_session=os.name != "nt")
    watched = tree(process)
    ended = threading.Event()
    seen = {"how": "finished", "peak": watched.used_mb(), "free": watched.free_mb()}

    def watch():
        limit = time.monotonic() + seconds
        while not ended.wait(WATCH_SECONDS):
            seen["peak"], seen["free"] = max(seen["peak"], watched.used_mb()), min(seen["free"], watched.free_mb())
            if seen["free"] < reserve_mb or time.monotonic() > limit:
                seen["how"] = "killed" if seen["free"] < reserve_mb else "hung"
                watched.stop()
                return

    watcher = threading.Thread(target=watch)
    watcher.start()
    try:
        with process.stdout, log.open("wb") as stream:
            for raw in process.stdout:
                stream.write(raw)
                stream.flush()
                line = raw.decode("utf-8", "replace").rstrip()
                if show(line):
                    print(line, flush=True)
        code = process.wait()
    finally:
        ended.set()
        watcher.join()
    how = "killed" if watched.killed_by_kernel() else seen["how"]
    return Ending(how, code, seen["peak"], seen["free"])


def console(bundle):
    return [bundle.dotnet, "exec", bundle.tools / "vstest/vstest.console.dll"]


def test_command(bundle, run, folder, seconds):
    settings = folder / "session.runsettings"
    settings.write_text(SETTINGS.format(timeout=int(seconds * 1000), selection=escape(run.selection)), encoding="utf-8")
    return [*console(bundle), bundle.tests(run.assembly), f"--Settings:{settings}", "--Blame",
            f"--ResultsDirectory:{folder}", "--logger:trx;LogFileName=results.trx", "--logger:console;verbosity=detailed"]


def describe(run):
    return {**asdict(run), "systems": list(run.systems)}
