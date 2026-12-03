#!/bin/sh
set -eu

[ "$#" -eq 4 ] || { echo "usage: $0 <build-dir> <rid> <new-stage-dir> <build-image>" >&2; exit 2; }
build=$1
rid=$2
out=$3
image=$4
scripts=$(dirname "$0")
python=${KhaozNativePython:-python3}

case "$rid" in
    linux-x64|linux-arm64) name=libkhaoz_native.so ;;
    osx-arm64) name=libkhaoz_native.dylib ;;
    win-x64) name=khaoz_native.dll ;;
    *) echo "Unsupported staging RID: $rid" >&2; exit 2 ;;
esac

mkdir "$out"
lib="$out/lib/$rid/$name"
symbols="$out/symbols/$rid"
mkdir -p "$(dirname "$lib")" "$symbols"
domains=$(sed -n 's/^KHAOZ_NATIVE_DOMAINS:STRING=//p' "$build/CMakeCache.txt" | tr -d '\r')
"$python" -B "$scripts/qualified_build.py" "$build" "$rid" "$lib" --domains="$domains"

case ";$domains;" in
    *";physics;"*)
        "$python" -B "$scripts/check-physics-probes.py" "$rid" "$lib" \
            --jolt-archive "$build/src/physics/jolt/Jolt.lib"
        ;;
esac

case "$rid" in
    linux-*)
        objcopy --only-keep-debug "$lib" "$symbols/$name.debug"
        strip --strip-unneeded "$lib"
        objcopy --add-gnu-debuglink="$symbols/$name.debug" "$lib"
        ;;
    osx-arm64)
        dsymutil "$build/$name" -o "$symbols/$name.dSYM"
        strip -x "$lib"
        ;;
    win-x64)
        cp "$build/khaoz_native.pdb" "$symbols/"
        ;;
esac

snapshot_scripts="$build/source/native/scripts"
facts=$("$python" -B "$snapshot_scripts/check-runtime-floor.py" "$rid" "$lib" --domains="$domains")
"$python" -B "$snapshot_scripts/check-native-abi.py" --binary "$rid" "$lib" --domains="$domains"
"$python" -B "$scripts/write-stage-inventory.py" "$build" "$rid" "$out" "$image" "$facts"
