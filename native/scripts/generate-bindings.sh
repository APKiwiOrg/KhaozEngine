#!/bin/sh
set -eu

cd "$(dirname "$0")/../.."
if [ "$#" -gt 1 ]; then
    echo "usage: $0 [core|world|shapes|dynamics|cloth|checkpoint]" >&2
    exit 2
fi
case "${1:-all}" in
    all) set -- core world shapes dynamics cloth checkpoint ;;
    core|world|shapes|dynamics|cloth|checkpoint) ;;
    *) echo "usage: $0 [core|world|shapes|dynamics|cloth|checkpoint]" >&2; exit 2 ;;
esac

# Freestanding C uses the same fixed consumer target on every host without a Windows SDK.
resource_dir=$("${CLANG:-clang}" -print-resource-dir)
for area do
    header="native/include/khaoz/khaoz_$area.h"
    [ "$area" = core ] || grep -Eq '(^|[[:space:]])(KHAOZ_API|typedef|struct|enum)[[:space:]]' "$header" || continue

    title=$(printf '%.1s' "$area" | tr '[:lower:]' '[:upper:]')${area#?}
    output="KhaozEngine.Physics.Jolt/Interop/KhaozNative.$title.g.cs"
    features="file-scoped-namespaces"
    if [ "$area" = core ]; then
        features="$features helper-types generated-code=type"
    fi

    # Only the selected header's declarations are traversed, even if it includes another ABI area.
    dotnet tool run ClangSharpPInvokeGenerator -- \
        --file "$header" --traverse "$header" --output "$output" \
        --language c --std c11 --resource-directory "$resource_dir" \
        --additional=--target=x86_64-pc-windows-msvc --additional=-ffreestanding \
        --namespace KhaozEngine.Native.Interop --method-class-name KhaozNative \
        --library-path khaoz_native --config types=windows \
        --include 'khaoz_*' 'KHAOZ_*' --exclude 'KHAOZ_*_H' KHAOZ_CALL KHAOZ_API \
        --with-access-specifier '*=Internal' --with-type khaoz_status=int khaoz_status_code=int --with-callconv 'khaoz_*=Cdecl' \
        --generate macro-bindings $features
    if [ "$area" = world ]; then
        awk '
            NR > 1 && $0 ~ /void khaoz_physics_cost_cloth_observer\(/ {
                print "#if KHAOZ_MANAGED_COST_PROBES"
                print previous
                print $0
                previous = "#endif"
                next
            }
            NR > 1 { print previous }
            { previous = $0 }
            END { print previous }
        ' "$output" > "$output.tmp"
        mv "$output.tmp" "$output"
    fi
done
