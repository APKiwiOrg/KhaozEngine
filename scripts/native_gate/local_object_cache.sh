#!/bin/bash
# local_object_cache.cmake puts this in front of every compile: CCACHE ROOT BUILD COMPILER ARGUMENTS...
set -eu
ccache=$1 root=$2 build=$3
shift 3
case ${!#} in
    *.c | *.cc | *.cpp | *.m | *.mm) ;;
    *) exec "$@" ;;
esac
# No path of the worktree enters an object or its dependency file. The compiler gets paths relative to the build
# folder, native/out/build/<preset>, with the cache and without it, and the object records them as native/...
rewritten=() output='' previous='' precompiled=''
for argument; do
    flag=''
    case $argument in
        -I*) flag=-I ;;
        -idirafter*) flag=-idirafter ;;
        -include-pch | -emit-pch) precompiled=yes ;;
    esac
    path=${argument#"$flag"}
    case $path in
        "$build"/*) path=${path#"$build"/} ;;
        "$build") path=. ;;
        "$root"/native/*) path=../../../${path#"$root"/native/} ;;
        "$root"/native) path=../../.. ;;
    esac
    rewritten+=("$flag$path")
    [[ $previous != -o ]] || output=$argument
    previous=$argument
done
rm -f "$output.ccache-log"
# A precompiled header holds the paths it was made from, so its users keep their command and are never cached.
[[ -z $precompiled ]] || rewritten=("$@")
# The second map is for what a precompiled or generated header includes by its full path. The compilation folder stays
# ".", so that the recorded native/... paths resolve from the root of the repository.
set -- "${rewritten[@]}" -ffile-compilation-dir=. "-ffile-prefix-map=../../../=native/" \
    "-ffile-prefix-map=$root/native/=native/"
# No date of one build may stay in an object that others take over.
export SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH-0}"

store="${XDG_CACHE_HOME:-$HOME/.cache}/khaozengine/objects"
if [[ -n $precompiled || ${KHAOZ_OBJECT_CACHE-} == off || ! -x $ccache ]] || ! mkdir -p "$store" 2>/dev/null || [[ ! -w $store ]]; then
    exec "$@"
fi
# /usr/bin/c++ only hands on to Apple's toolchain, so its content says nothing about the compiler behind it.
if ! clang=$(xcrun --find clang) || ! sdk=$(xcrun --show-sdk-path); then
    exec "$@"
fi
for name in ${!CCACHE_@}; do
    unset "$name"
done
export CCACHE_CONFIGPATH=/dev/null CCACHE_DIR="$store" CCACHE_MAXSIZE=10G CCACHE_NODIRECT=1 \
    CCACHE_COMPILERCHECK=content CCACHE_EXTRAFILES="$clang:$sdk/SDKSettings.json" \
    CCACHE_STATSLOG="$PWD/$output.ccache-log" CCACHE_PREFIX_CPP=local_object_inputs.py \
    KHAOZ_OBJECT_ROOT="$root" PATH="${BASH_SOURCE[0]%/*}:$PATH" LC_ALL=C
exec "$ccache" "$@"
