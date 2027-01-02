#!/bin/sh
# object_store.sh STORE TOOLS SDK BUILD NATIVE COMPILER ARGUMENTS...
# Compiles through Apple's cache, which takes only the compiler of its own toolchain. Whatever fails there is compiled
# plain, so the store can slow a build down and never end it.
store=$1 tools=$2 sdk=$3 build=$4 native=$5 compiler=$6
shift 6
case $compiler in
*/c++) real=clang++ ;;
*/cc) real=clang ;;
*) real=${compiler##*/} ;;
esac

if said=$(LLVM_CACHE_CAS_PATH=$store LLVM_CACHE_PREFIX_MAPS="$build=/^build;$native=/^src" SDKROOT=$sdk \
    "$tools/clang-cache" "$tools/$real" "$@" -Rcompile-job-cache 2>&1); then
    printf '%s\n' "$said"
    exit 0
fi

# A plain compiler cannot read a precompiled header of the store, so it parses the header that the next option names.
count=$# skip=0
while [ "$count" -gt 0 ]; do
    word=$1
    shift
    count=$((count - 1))
    if [ "$skip" -gt 0 ]; then
        skip=$((skip - 1))
    elif [ "$word" = -Xclang ] && [ "$1" = -include-pch ]; then
        skip=3
    else
        set -- "$@" "$word"
    fi
done
"$compiler" "$@" "-ffile-prefix-map=$native=/^src" "-ffile-prefix-map=$build=/^build" || exit
printf 'object store: compiled plain after: %s\n' "$(printf '%s\n' "$said" | grep -m 1 error)"
