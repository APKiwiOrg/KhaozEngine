"""Run one Vulkan WSI probe in an isolated X11 or Wayland session."""

import argparse
import os
import socket
import subprocess
import sys
import tempfile
from pathlib import Path


def run_x11(command):
    env = dict(os.environ, XDG_SESSION_TYPE="x11")
    env.pop("WAYLAND_DISPLAY", None)
    env.pop("WAYLAND_SOCKET", None)
    return subprocess.run(["xvfb-run", "-a", *command], env=env, check=False).returncode


def run_wayland(command):
    with tempfile.TemporaryDirectory(prefix="ke-wsi-") as directory:
        address = str(Path(directory, "ready"))
        env = dict(os.environ, XDG_RUNTIME_DIR=directory, XDG_SESSION_TYPE="wayland",
                   WAYLAND_DISPLAY="ke-wsi", NOTIFY_SOCKET=address)
        env.pop("WAYLAND_SOCKET", None)
        client_env = env.copy()
        client_env.pop("DISPLAY", None)
        with socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM) as ready:
            ready.bind(address)
            ready.settimeout(30)
            with subprocess.Popen(
                ["weston", "--no-config", "--backend=x11", "--renderer=pixman", "--modules=systemd-notify.so",
                 "--socket=ke-wsi", "--idle-time=0"], env=env
            ) as compositor:
                try:
                    if b"READY=1" not in ready.recv(512).splitlines():
                        raise RuntimeError("Weston did not report readiness")
                    return subprocess.run(command, env=client_env, check=False).returncode
                finally:
                    compositor.terminate()
                    try:
                        compositor.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        compositor.kill()
                        compositor.wait()


def main():
    if "--" in sys.argv[1:]:
        separator = sys.argv.index("--")
        parser = argparse.ArgumentParser(description="Run a command in a qualified Vulkan WSI session.")
        parser.add_argument("window_system", choices=("x11", "wayland"))
        parser.add_argument("--inside-xvfb", action="store_true", help=argparse.SUPPRESS)
        session = parser.parse_args(sys.argv[1:separator])
        command = sys.argv[separator + 1:]
        if not command:
            parser.error("A command is required after --")
        if session.window_system == "x11":
            return run_x11(command)
        if session.inside_xvfb:
            return run_wayland(command)
        return run_x11([sys.executable, "-B", str(Path(__file__).resolve()), "wayland", "--inside-xvfb", "--", *command])

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("window_system", choices=("x11", "wayland"))
    parser.add_argument("binary", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--profile")
    parser.add_argument("--root", type=Path)
    parser.add_argument("--scene", action="store_true")
    parser.add_argument("--inside-session", action="store_true", help=argparse.SUPPRESS)
    parser.add_argument("--inside-xvfb", action="store_true", help=argparse.SUPPRESS)
    args = parser.parse_args()
    if bool(args.profile) != bool(args.root) or (args.scene and not args.profile):
        parser.error("--profile and --root are required together")
    binaries = [args.binary.resolve(strict=True), args.candidate.resolve(strict=True)]
    if args.inside_session:
        results = [subprocess.run([binary, args.window_system], check=False).returncode for binary in binaries]
        print(f"raw-exit={results[0]} candidate-exit={results[1]}", flush=True)
        if args.profile:
            comparison = Path(__file__).with_name("run-managed.py").resolve()
            kind = {"x11": "X11", "wayland": "Wayland"}[args.window_system]
            app = [sys.executable, "-B", comparison, kind, args.profile, args.root]
            results.append(subprocess.run(app, check=False).returncode)
            if args.scene:
                results.append(subprocess.run([*app, "--scene"], check=False).returncode)
        return int(any(results))
    command = [sys.executable, "-B", str(Path(__file__).resolve()), args.window_system,
               *(str(binary) for binary in binaries), "--inside-session"]
    if args.profile:
        command.extend(["--profile", args.profile, "--root", str(args.root.resolve())])
    if args.scene:
        command.append("--scene")
    if args.window_system == "x11":
        return run_x11(command)
    if args.inside_xvfb:
        return run_wayland(command)
    launcher = [item for item in command if item != "--inside-session"]
    return run_x11([*launcher, "--inside-xvfb"])


if __name__ == "__main__":
    raise SystemExit(main())
