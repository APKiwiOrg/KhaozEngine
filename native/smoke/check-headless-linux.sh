#!/bin/sh
set -eu

cache=
if [ "${1:-}" = "--loader-cache" ]; then
    cache=$(LC_ALL=C ldconfig -p)
    shift
fi
[ "$#" -gt 0 ] || { echo "Pass the container's system library directories." >&2; exit 2; }
sdl=$(dirname "$0")/../third_party/sdl3
families=$(awk '
    /^[ \t]*foreach\(_LIB X11 / {
        sub(/^[ \t]*foreach\(_LIB /, "")
        sub(/\).*$/, "")
        for (i = 1; i <= NF; i++) printf "lib%s ", $i
        x11 = 1
    }
    /FindLibraryAndSONAME\((wayland-|xkbcommon)/ {
        sub(/^.*FindLibraryAndSONAME\(/, "")
        printf "lib%s ", $1
        wayland = 1
    }
    END { if (!x11 || !wayland) exit 1 }
' "$sdl/cmake/sdlchecks.cmake")

if [ -n "${LD_LIBRARY_PATH:-}" ]; then
    remaining=$(printf '%s' "$LD_LIBRARY_PATH" | tr ';' ':')
    while :; do
        directory=${remaining%%:*}
        case "$directory" in
            *\$*) echo "Cannot qualify a tokenized LD_LIBRARY_PATH: $directory" >&2; exit 2 ;;
            /*) ;;
            *) directory=./$directory ;;
        esac
        if [ -d "$directory" ]; then
            set -- "$@" "$directory"
        fi
        case "$remaining" in
            *:*) remaining=${remaining#*:} ;;
            *) break ;;
        esac
    done
fi

# The loader can search an execute-only directory even though find cannot enumerate it.
files=$(find -L "$@" \( -type d ! -exec test -x '{}' \; -prune \) -o -name '*.so*' -print)
libraries=$(printf '%s\n%s\n' "$cache" "$files" | awk -v families="$families" '
    BEGIN { n = split(families, names); for (i = 1; i <= n; i++) selected[names[i]] = 1 }
    function matches(name) {
        sub(/^.*\//, "", name)
        return sub(/\.so(\..*)?$/, "", name) &&
            (name in selected || name ~ /^lib(X11-|xcb|wayland-|xkbcommon|asound|pulse|pipewire|vulkan)/)
    }
    matches($0) || (/ => / && matches($1)) { print }
')
if [ -n "$libraries" ]; then
    printf 'Headless Linux smoke found optional libraries:\n%s\n' "$libraries" >&2
    exit 1
fi
echo "Headless Linux smoke verified absence of X11, Wayland, xkbcommon, ALSA, PulseAudio, PipeWire and Vulkan libraries"
