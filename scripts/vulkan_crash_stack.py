"""Run one test command on Linux and write the native stack of every process that crashes as text."""

import argparse
from contextlib import contextmanager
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
from vulkan_hardware_memory import RESERVE_MB

CORE_PATTERN = Path("/proc/sys/kernel/core_pattern")
STACK_SECONDS = 60
VSTEST = "vstest.console.dll"
# vstest keeps what a test host writes to its error stream out of the console, and the Vulkan loader writes there.
HOST_ERROR = "Test host standard error line: "
# Only root can raise a hard limit. Without it the dump goes as far as the machine allows, and the command always starts.
WITH_DUMPS = ("sh", "-c", 'sudo -n prlimit --pid $$ --core=unlimited:unlimited 2>/dev/null '
              '|| ulimit -S -c "$(ulimit -H -c)"; exec "$@"', "sh")
FRAME = re.compile(r"^#(\d+)\s+(?:(0x[0-9a-f]+) in )?(<signal handler called>|\S+)")
ADDRESS = re.compile(r"0x[0-9a-f]+")
ARGUMENT = re.compile(r"\b(\w+)=(?!=)[^,)]*")
OUTSIDE = "outside every library"
# What vstest, the tests and the audit library leave for a run's record. The evidence is public, so any other new file goes.
RUN_FILES = ("results.trx", "Sequence_*.xml", "observations/vulkan-*.jsonl", "observations/*.audit.jsonl",
             "observations/*.device.json", "observations/*.pumps.json")
WORD_BYTES = 8
# Linux maps nothing this low, so such an address is a null pointer with a small offset.
NULL_PAGE = 4096
THREADS, REGISTERS, SIGNAL, STACK = ("crashing thread", "every thread"), "registers", "signal", "stack memory"
GDB = ("set pagination off", "set width 0", "set print frame-arguments none", "set backtrace past-main on",
       f"echo == {THREADS[0]}\\n", "bt 64", f"echo == {REGISTERS}\\n", "info registers",
       f"echo == {SIGNAL}\\n", "p $_siginfo", f"echo == {STACK}\\n", "x/256ag $sp",
       f"echo == {THREADS[1]}\\n", "thread apply all bt 64")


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


def code_at(address, events):
    """The library and offset of an address, and whether that library had left the process by then."""
    held = []
    for event in events:
        name = Path(event["library"]).name
        if event["event"] == "load":
            held.append({**event, "name": name, "left": False})
        elif there := [library for library in held if library["name"] == name and not library["left"]]:
            there[-1]["left"] = True
    # An address of a library that left can belong to a later one.
    for library in sorted(reversed(held), key=lambda library: library["left"]):
        if 0 <= address - library["base"] < library["size"]:
            return f"{library['name']}+{address - library['base']:#x}", library["left"]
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
    code, left = frames[0][0] and code_at(int(frames[0][0], 16), events) or ("", False)
    return f"unloaded code: {code}" if left else "other"


def publishable(stack, events):
    """What of the debugger's text may be public. A value of the process stays only as a place in a library."""
    def where(word):
        code, left = code_at(int(word, 16), events) or ("", False)
        return f"{code} (unloaded)" if left else code

    # A line that none of these branches can read is dropped.
    kept, section, words = [], "", 0
    for line in stack.splitlines():
        if line in {f"== {name}" for name in (*THREADS, REGISTERS, SIGNAL, STACK)}:
            section = line[3:]
            kept.append(line)
        elif section in THREADS:
            if FRAME.match(line):
                kept.append(ADDRESS.sub(lambda found: where(found[0]) or OUTSIDE, ARGUMENT.sub(r"\1=...", line)))
            elif found := re.match(r"Thread \d+", line):
                kept.append(found[0])
        elif section == REGISTERS:
            if (found := re.match(r"(\w+)\s+(0x[0-9a-f]+)", line)) and (code := where(found[2])):
                kept.append(f"{found[1]} {code}")
        elif section == SIGNAL:
            kept += re.findall(r"\b(?:si_signo|si_code) = -?\d+", line)
            for word in re.findall(r"\bsi_addr = (0x[0-9a-f]+)[,}]", line)[:1]:
                kept.append(f"si_addr = {'null' if int(word, 16) < NULL_PAGE else where(word) or OUTSIDE}")
        elif section == STACK:
            for word in re.findall(r"\t(0x[0-9a-f]+)", line):
                kept += [f"sp+{words * WORD_BYTES:#x} {code}"] if (code := where(word)) else []
                words += 1
    return kept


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


def read_dump(dump, events, deadline):
    """What the evidence says about one crash, and the lines of its stack."""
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
        read = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=remaining(deadline),
                              env={**os.environ, "DEBUGINFOD_URLS": ""})
        stack = read.stdout.decode("utf-8", "replace")
        crash["stack_seconds"] = round(time.monotonic() - started, 1)
        if not crashing_frames(stack):
            crash["error"] = f"the debugger named no frame, exit {read.returncode}"
    except (OSError, subprocess.SubprocessError) as error:
        crash["error"] = str(error)
        stack = (getattr(error, "stdout", None) or b"").decode("utf-8", "replace")
    lines = publishable(stack, events)
    frames = [line for _, _, line in crashing_frames("\n".join(lines) + "\n")[:12]]
    return {**crash, "place": place(crashing_frames(stack), events), "frames": frames}, lines


def drop_unknown(folder, before, own):
    """Remove each new file that is neither the collector's own nor one of a test run, and return the names."""
    dropped = []
    for path in sorted(set(folder.rglob("*")) - before):
        known = path in own or any(path.match(name) for name in RUN_FILES)
        if path.is_symlink() or path.is_file() and not known:
            path.unlink()
            dropped.append(str(path.relative_to(folder)))
    return dropped


def watch(command, env, folder, seconds, stack_seconds, own, **options):
    """Run the command, write what its crashes leave, and add each file written to the collector's own."""
    def write(name, lines):
        (folder / name).write_text("\n".join(lines) + "\n", encoding="utf-8")
        own.add(folder / name)

    with tempfile.TemporaryDirectory(prefix="ke-crash-") as scratch:
        scratch = Path(scratch)
        if any(Path(part).name == VSTEST for part in command):
            command = [*command, f"--Diag:{scratch / 'vstest.log'};tracelevel=warning"]
        env = {"VK_LOADER_DEBUG": "all", **env, "LD_DEBUG": "files", "LD_DEBUG_OUTPUT": str(scratch / "libraries")}
        started = time.monotonic()
        with dumps_in(scratch) as problem:
            ending = launch([*WITH_DUMPS, *command], env, folder / "run.log", seconds, **options)
        elapsed = round(time.monotonic() - started, 1)
        crashes, unread, deadline = [], 0, time.monotonic() + stack_seconds
        for dump in sorted(scratch.glob("core.*")):
            process = dump.name.split(".")[2]
            loaded = scratch / f"libraries.{process}"
            # The core pattern holds for the whole machine. Only a process of this command leaves such a record.
            if loaded.is_file():
                events = library_events(loaded.read_text(errors="replace").splitlines())
                write(f"libraries-{process}.txt",
                      [f"{event['event']} {event['library']} {event.get('base', 0):#x}" for event in events])
                crash, stack = read_dump(dump, events, deadline)
                write(f"stack-{process}.txt", stack)
                crashes.append(crash)
            else:
                unread += 1
            dump.unlink()
        if (scratch / "vstest.log").is_file():
            lines = (scratch / "vstest.log").read_text(encoding="utf-8", errors="replace").splitlines()
            write("host-errors.log", [line.partition(HOST_ERROR)[2] for line in lines if HOST_ERROR in line])
    return {"driver_kept": env.get(KEEP_DRIVER) == "1", "how": ending.how, "code": ending.code, "seconds": elapsed,
            "crashes": crashes, "unread": unread, **({"error": problem} if problem else {})}, ending


def capture(command, env, folder, seconds, stack_seconds=STACK_SECONDS, *, cwd=None, show=lambda line: False,
            reserve_mb=RESERVE_MB):
    """Run the command as `launch` does, then take at most `stack_seconds` to say where a process of it crashed."""
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    command = [str(part) for part in command]
    before, own = set(folder.rglob("*")), {folder / "run.log"}
    try:
        record, ending = watch(command, env, folder, seconds, stack_seconds, own, cwd=cwd, show=show, reserve_mb=reserve_mb)
    finally:
        removed = drop_unknown(folder, before, own)
    record = {**record, "removed": removed}
    (folder / "crash.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    return {**record, "ending": ending}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--seconds", type=int, default=60)
    parser.add_argument("--stack-seconds", type=int, default=STACK_SECONDS)
    parser.add_argument("--no-memory-reserve", action="store_true", help="leave a machine without memory to the kernel")
    parser.add_argument("command", nargs=argparse.REMAINDER, metavar="-- command")
    args = parser.parse_args()
    command = args.command[1:] if args.command[:1] == ["--"] else args.command
    record = capture(command, dict(os.environ), args.evidence, args.seconds, args.stack_seconds, show=lambda line: True,
                     reserve_mb=0 if args.no_memory_reserve else RESERVE_MB)
    print((args.evidence / "crash.json").read_text(encoding="utf-8"))
    if count := len(record["crashes"]):
        print(f"::notice::{count} core dump(s) of crashed processes were read on this runner and deleted, because a dump holds "
              f"the memory and the environment of its process. The report is in {args.evidence.name}.")
    # The kernel can kill a process that is none of the command's. The exit code says whether the command got through.
    return int(record["how"] == "hung" or record["code"] != 0 or bool(record["crashes"]))


if __name__ == "__main__":
    sys.exit(main())
