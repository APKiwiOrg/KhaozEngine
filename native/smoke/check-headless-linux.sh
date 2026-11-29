#!/bin/sh
set -eu

[ "$#" -gt 0 ] || { echo "Pass the container's system library directories." >&2; exit 2; }
libraries=$(find -H "$@" \( \
    -name 'libX11*.so*' -o -name 'libxcb*.so*' -o -name 'libwayland-*.so*' -o -name 'libxkbcommon*.so*' -o \
    -name 'libasound*.so*' -o -name 'libpulse*.so*' -o -name 'libpipewire*.so*' -o -name 'libvulkan*.so*' \
    \) -print)
if [ -n "$libraries" ]; then
    printf 'Headless Linux smoke found optional libraries:\n%s\n' "$libraries" >&2
    exit 1
fi
echo "Headless Linux smoke verified absence of X11, Wayland, xkbcommon, ALSA, PulseAudio, PipeWire and Vulkan libraries"
