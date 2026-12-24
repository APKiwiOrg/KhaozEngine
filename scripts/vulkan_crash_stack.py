"""Run one test command on Linux and write the native stack of every process that crashes as text."""

import argparse
from contextlib import contextmanager
import gzip
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time

from vulkan_hardware_host import KEEP_DRIVER, launch

CORE_PATTERN = Path("/proc/sys/kernel/core_pattern")
STACK_SECONDS = 60
KEPT_DUMP_MB = 200
VSTEST = "vstest.console.dll"
# vstest keeps what a test host writes to its error stream out of the console, and the Vulkan loader writes there.
HOST_ERROR = "Test host standard error line: "
# Only root can raise a hard limit. Without it the dump goes as far as the machine allows, and the command always starts.
WITH_DUMPS = ("sh", "-c", 'sudo -n prlimit --pid $$ --core=unlimited:unlimited 2>/dev/null '
              '|| ulimit -S -c "$(ulimit -H -c)"; exec "$@"', "sh")
FRAME = re.compile(r"^#(\d+)\s+(?:(0x[0-9a-f]+) in )?(<signal handler called>|\S+)")
GDB = ("set pagination off", "set width 0", "set print frame-arguments none", "set backtrace past-main on",
       "echo == crashing thread\\n", "bt 64", "echo == registers\\n", "info registers",
       "echo == signal\\n", "p $_siginfo", "echo == stack memory\\n", "x/256ag $sp",
       "echo == libraries\\n", "info sharedlibrary", "echo == every thread\\n", "thread apply all bt 64")


def sudo(command, **options):
    return subprocess.run(["sudo", "-n", *command], check=True, stdout=subprocess.DEVNULL, **options)


def write_pattern(content):
    """Tell the kernel where core dumps go, or say why that was refused."""
    try:
        sudo(["tee", str(CORE_PATTERN)], input=content)
    except (OSError, subprocess.SubprocessError) as error:
        return f"no core dump: {error}"


@contextmanager
def dumps_in(folder):
    """Let the kernel write each core dump to the folder, named by signal, process and program."""
    before = CORE_PATTERN.read_bytes()
    try:
        yield write_pattern(f"{folder}/core.%s.%p.%E".encode())
    finally:
        write_pattern(before)


def library_events(lines):
    """Read glibc's own record of the libraries a process loaded and unloaded, in order."""
    events, name = [], None
    for line in lines:
        if found := re.search(r"file=(\S+) \[\d+\];  (generating|destroying) link map", line):
            name = found[1]
            if found[2] == "destroying":
                events.append({"event": "unload", "library": name})
        elif name and (found := re.search(r"dynamic: \S+\s+base: 0x([0-9a-f]+)\s+size: 0x([0-9a-f]+)", line)):
            events.append({"event": "load", "library": name, "base": int(found[1], 16), "size": int(found[2], 16)})
    return events


def unloaded_code(address, events):
    """The library and offset an address belonged to, if that library had left the process."""
    held = {}
    for event in events:
        key = Path(event["library"]).name
        held[key] = {**held.get(key, {}), **event}
    for name, last in held.items():
        if last["event"] == "unload" and 0 <= address - last.get("base", address + 1) < last["size"]:
            return f"{name}+{address - last['base']:#x}"
    return None


def crashing_frames(stack):
    """The frames of the crashing thread, without those of a signal handler that ran on top of the crash."""
    text = stack.partition("== crashing thread\n")[2].partition("== registers\n")[0]
    frames = [(found[2], found[3], line.strip()) for line in text.splitlines() if (found := FRAME.match(line))]
    handlers = [index for index, frame in enumerate(frames) if frame[1] == "<signal handler called>"]
    return frames[handlers[-1] + 1:] if handlers else frames


def place(frames, events):
    if not frames:
        return "unknown"
    if any(name == "vkDestroyInstance" for _, name, _ in frames):
        return "vkDestroyInstance"
    if frames[0][0] and (code := unloaded_code(int(frames[0][0], 16), events)):
        return f"unloaded code: {code}"
    return "other"


def remaining(deadline):
    return max(1, int(deadline - time.monotonic()))


def install_debugger(deadline):
    """Install gdb, which happens only once something has crashed."""
    def apt(*words):
        # Only root can stop apt, so the limit runs under sudo as well.
        sudo(["timeout", str(remaining(deadline)), "env", "DEBIAN_FRONTEND=noninteractive", "apt-get", "-qq", *words])

    try:
        apt("install", "-y", "--no-install-recommends", "gdb")
    except subprocess.CalledProcessError:
        apt("update")
        apt("install", "-y", "--no-install-recommends", "gdb")


def keep(dump, megabytes, folder):
    """Without a stack the dump itself is the evidence, unless it is too large to upload."""
    if megabytes <= KEPT_DUMP_MB:
        with dump.open("rb") as source, gzip.open(folder / f"core-{dump.name.split('.')[2]}.gz", "wb", 1) as target:
            shutil.copyfileobj(source, target)


def read_dump(dump, events, folder, deadline):
    _, number, process, program = dump.name.split(".", 3)
    crash = {"signal": signal.Signals(int(number)).name, "process": int(process), "program": program.replace("!", "/"),
             "dump_mb": dump.stat().st_blocks * 512 >> 20}
    try:
        started = time.monotonic()
        if not shutil.which("gdb"):
            install_debugger(deadline)
        crash["debugger_seconds"] = round(time.monotonic() - started, 1)
        started = time.monotonic()
        command = ["gdb", "--batch", "-nx", *(part for line in GDB for part in ("-ex", line)), crash["program"], str(dump)]
        stack = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=remaining(deadline),
                               env={**os.environ, "DEBUGINFOD_URLS": ""}).stdout.decode("utf-8", "replace")
        crash["stack_seconds"] = round(time.monotonic() - started, 1)
    except (OSError, subprocess.SubprocessError) as error:
        crash["error"] = str(error)
        partial = getattr(error, "stdout", None) or b""
        stack = partial.decode("utf-8", "replace")
        keep(dump, crash["dump_mb"], folder)
    (folder / f"stack-{process}.txt").write_text(stack, encoding="utf-8")
    frames = crashing_frames(stack)
    return {**crash, "place": place(frames, events), "frames": [line for _, _, line in frames[:12]]}


def capture(command, env, folder, seconds, stack_seconds=STACK_SECONDS, *, cwd=None, show=lambda line: False):
    """Run the command as `launch` does, then take at most `stack_seconds` to say where a process of it crashed."""
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    command = [str(part) for part in command]
    with tempfile.TemporaryDirectory(prefix="ke-crash-") as scratch:
        scratch = Path(scratch)
        if any(Path(part).name == VSTEST for part in command):
            command.append(f"--Diag:{scratch / 'vstest.log'};tracelevel=warning")
        env = {**env, "VK_LOADER_DEBUG": "all", "LD_DEBUG": "files", "LD_DEBUG_OUTPUT": str(scratch / "libraries")}
        started = time.monotonic()
        with dumps_in(scratch) as problem:
            ending = launch([*WITH_DUMPS, *command], env, folder / "run.log", seconds, cwd=cwd, show=show)
        elapsed = round(time.monotonic() - started, 1)
        crashes, deadline = [], time.monotonic() + stack_seconds
        for dump in sorted(scratch.glob("core.*")):
            record = scratch / f"libraries.{dump.name.split('.')[2]}"
            events = library_events(record.read_text(errors="replace").splitlines()) if record.is_file() else []
            lines = [f"{event['event']} {event['library']} {event.get('base', 0):#x}" for event in events]
            (folder / f"libraries-{dump.name.split('.')[2]}.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
            crashes.append(read_dump(dump, events, folder, deadline))
            dump.unlink()
        if (scratch / "vstest.log").is_file():
            lines = (scratch / "vstest.log").read_text(encoding="utf-8", errors="replace").splitlines()
            errors = [line.partition(HOST_ERROR)[2] for line in lines if HOST_ERROR in line]
            (folder / "host-errors.log").write_text("\n".join(errors) + "\n", encoding="utf-8")
    record = {"driver_kept": env.get(KEEP_DRIVER) == "1", "how": ending.how, "code": ending.code, "seconds": elapsed,
              "crashes": crashes, **({"error": problem} if problem else {})}
    (folder / "crash.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    return {**record, "ending": ending}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--seconds", type=int, default=60)
    parser.add_argument("--stack-seconds", type=int, default=STACK_SECONDS)
    parser.add_argument("command", nargs=argparse.REMAINDER, metavar="-- command")
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ["--"] else args.command
    record = capture(command, dict(os.environ), args.evidence, args.seconds, args.stack_seconds, show=lambda line: True)
    print((args.evidence / "crash.json").read_text(encoding="utf-8"))
    return int(record["how"] != "finished" or record["code"] != 0 or bool(record["crashes"]))


if __name__ == "__main__":
    sys.exit(main())
