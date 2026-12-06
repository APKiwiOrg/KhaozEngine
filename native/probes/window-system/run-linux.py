"""Run one Vulkan WSI probe in an isolated X11 or Wayland session."""

import argparse
import os
import socket
import subprocess
import sys
import tempfile
from pathlib import Path


def run_x11(command):
    env = os.environ.copy()
    env.pop("WAYLAND_DISPLAY", None)
    env.pop("WAYLAND_SOCKET", None)
    return subprocess.run(["xvfb-run", "-a", *command], env=env, check=False).returncode


def run_wayland(command):
    with tempfile.TemporaryDirectory(prefix="ke-wsi-") as directory:
        address = str(Path(directory, "ready"))
        env = dict(os.environ, XDG_RUNTIME_DIR=directory, WAYLAND_DISPLAY="ke-wsi", NOTIFY_SOCKET=address)
        env.pop("DISPLAY", None)
        env.pop("WAYLAND_SOCKET", None)
        with socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM) as ready:
            ready.bind(address)
            ready.settimeout(30)
            with subprocess.Popen(
                ["weston", "--no-config", "--backend=headless", "--modules=systemd-notify.so",
                 "--socket=ke-wsi", "--idle-time=0"], env=env
            ) as compositor:
                try:
                    if b"READY=1" not in ready.recv(512).splitlines():
                        raise RuntimeError("Weston did not report readiness")
                    return subprocess.run(command, env=env, check=False).returncode
                finally:
                    compositor.terminate()
                    try:
                        compositor.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        compositor.kill()
                        compositor.wait()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("window_system", choices=("x11", "wayland"))
    parser.add_argument("binary", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--inside-session", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    binaries = [args.binary.resolve(strict=True), args.candidate.resolve(strict=True)]
    if args.inside_session:
        results = [subprocess.run([binary, args.window_system], check=False).returncode for binary in binaries]
        print(f"raw-exit={results[0]} candidate-exit={results[1]}", flush=True)
        return int(any(results))
    command = [sys.executable, "-B", str(Path(__file__).resolve()), args.window_system,
               *(str(binary) for binary in binaries), "--inside-session"]
    launch = run_x11 if args.window_system == "x11" else run_wayland
    return launch(command)


if __name__ == "__main__":
    raise SystemExit(main())
