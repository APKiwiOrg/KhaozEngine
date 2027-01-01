#!/bin/sh
set -eu

cd "$(dirname "$0")/../.."
if [ "$#" -gt 1 ] || { [ "$#" -eq 1 ] && [ "$1" != --check ]; }; then
    echo "usage: $0 [--check]" >&2
    exit 2
fi

output_dir=native/managed
if [ "${1:-}" = --check ]; then
    output_dir=$(mktemp -d)
    trap 'rm -rf -- "$output_dir"' EXIT
fi

# A freestanding target requires no Windows SDK on the generation host.
resource_dir=$("${CLANG:-clang}" -print-resource-dir)
while IFS=' ' read -r area _ || [ -n "$area" ]; do
    header="native/include/khaoz/khaoz_$area.h"
    title=$(printf '%.1s' "$area" | tr '[:lower:]' '[:upper:]')${area#?}
    file="KhaozNative.$title.g.cs"
    set -- file-scoped-namespaces
    headers=$header
    if [ "$area" = core ]; then
        set -- "$@" helper-types generated-code=type
        headers="$header native/include/khaoz/khaoz_abi_version.h"
    fi

    # shellcheck disable=SC2086 # The core area has two headers, and no path here holds a space.
    dotnet tool run ClangSharpPInvokeGenerator -- \
        --file $headers --traverse $headers --output "$output_dir/$file" \
        --language c --std c11 --resource-directory "$resource_dir" \
        --additional=--target=x86_64-pc-windows-msvc --additional=-ffreestanding \
        --namespace KhaozEngine.Native.Interop --method-class-name KhaozNative \
        --library-path khaoz_native --config types=windows \
        --include 'khaoz_*' 'KHAOZ_*' --exclude 'KHAOZ_*_H' KHAOZ_CALL KHAOZ_API \
        --with-access-specifier '*=Internal' --with-type khaoz_status=int khaoz_status_code=int --with-callconv 'khaoz_*=Cdecl' \
        --with-suppressgctransition 'khaoz_worldmath_*' khaoz_tiles_query_corner_cm khaoz_tiles_query_lattice_height \
        --generate macro-bindings "$@"

    if [ "$output_dir" != native/managed ]; then
        diff -u "native/managed/$file" "$output_dir/$file"
    fi
done < native/areas.txt
