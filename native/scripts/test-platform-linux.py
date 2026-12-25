"""Run the SDL desktop contract against separate X11 and Wayland servers on hosted Linux."""

import os
import socket
import subprocess
import sys
import tempfile
from pathlib import Path


def exercise(executable):
    def run(case, driver, session, *display, **variables):
        subprocess.run([*display, str(executable), "--khaoz-expect-cases=1", "--test-suite=platform",
                        f"--test-case={case}"],
                       env={**session, "KE_NATIVE_DESKTOP_TEST_DRIVER": driver, **variables}, check=True)

    xvfb = ("xvfb-run", "-a")
    x11 = dict(os.environ)
    x11.pop("WAYLAND_DISPLAY", None)
    run("WindowAbiDesktopDriver", "x11", x11, *xvfb)
    run("WindowAbiDesktopDriverChoice", "x11", x11, *xvfb)

    with tempfile.TemporaryDirectory(prefix="ke-wayland-") as directory:
        address = str(Path(directory) / "ready")
        wayland = dict(os.environ, XDG_RUNTIME_DIR=directory, WAYLAND_DISPLAY="ke-wayland",
                       NOTIFY_SOCKET=address)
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
                run("WindowAbiDesktopDriver", "wayland", wayland)
                # Weston draws no window frame. Without fifo-v1 SDL takes X11 by itself, so the order is checked too.
                unframed = {"KE_NATIVE_DESKTOP_TEST_ORDER": "x11,wayland"}
                run("WindowAbiDesktopDriverChoice", "x11", wayland, *xvfb, **unframed)
                run("WindowAbiDesktopDriverChoice", "wayland", wayland, **unframed)
                run("WindowAbiDesktopDriverChoice", "wayland", wayland, *xvfb,
                    SDL_VIDEO_DRIVER="wayland", KE_NATIVE_DESKTOP_TEST_ORDER="wayland")
            finally:
                compositor.terminate()
                compositor.wait(timeout=10)


if __name__ == "__main__":
    exercise(Path(sys.argv[1]).resolve())
