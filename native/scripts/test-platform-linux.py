"""Run the SDL desktop contract against separate X11 and Wayland servers on hosted Linux."""

import os
import socket
import subprocess
import sys
import tempfile
from pathlib import Path


def exercise(executable):
    test = [str(executable), "--khaoz-expect-cases=1", "--test-suite=platform",
            "--test-case=WindowAbiDesktopDriver"]
    x11 = dict(os.environ, KE_NATIVE_DESKTOP_TEST_DRIVER="x11")
    x11.pop("WAYLAND_DISPLAY", None)
    subprocess.run(["xvfb-run", "-a", *test], env=x11, check=True)

    with tempfile.TemporaryDirectory(prefix="ke-wayland-") as directory:
        address = str(Path(directory) / "ready")
        wayland = dict(os.environ, XDG_RUNTIME_DIR=directory, WAYLAND_DISPLAY="ke-wayland",
                       NOTIFY_SOCKET=address, KE_NATIVE_DESKTOP_TEST_DRIVER="wayland")
        wayland.pop("DISPLAY", None)
        with socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM) as ready:
            ready.bind(address)
            ready.settimeout(30)
            compositor = subprocess.Popen(
                ["weston", "--no-config", "--backend=headless-backend.so", "--modules=systemd-notify.so",
                 "--socket=ke-wayland", "--idle-time=0"], env=wayland)
            try:
                if b"READY=1" not in ready.recv(512).splitlines():
                    raise RuntimeError("Weston did not report readiness")
                subprocess.run(test, env=wayland, check=True)
            finally:
                compositor.terminate()
                compositor.wait(timeout=10)


if __name__ == "__main__":
    exercise(Path(sys.argv[1]).resolve())
