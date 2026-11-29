#!/bin/sh
set -eu

[ "$#" -eq 3 ] || { echo "usage: $0 <build-dir> <rid> <out-dir>" >&2; exit 2; }
build=$1
rid=$2
out=$3
lib="$out/lib/$rid"
symbols="$out/symbols/$rid"

case "$rid" in
    linux-x64|linux-arm64) file=libkhaoz_native.so ;;
    osx-arm64) file=libkhaoz_native.dylib ;;
    win-x64) file=khaoz_native.dll ;;
    *) echo "$0: unknown RID $rid" >&2; exit 2 ;;
esac

mkdir -p "$lib" "$symbols"
cp "$build/$file" "$lib/"
case "$rid" in
    linux-*)
        objcopy --only-keep-debug "$lib/$file" "$symbols/$file.debug"
        strip --strip-unneeded "$lib/$file"
        objcopy --add-gnu-debuglink="$symbols/$file.debug" "$lib/$file"
        ;;
    osx-arm64)
        dsymutil "$build/$file" -o "$symbols/$file.dSYM"
        strip -x "$lib/$file"
        ;;
    win-x64)
        cp "$build/khaoz_native.pdb" "$symbols/"
        ;;
esac
