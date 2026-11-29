#!/bin/sh
set -eu

third_party=$(CDPATH= cd -- "$(dirname -- "$0")/../third_party" && pwd)
jolt_manifest="$third_party/jolt/files.sha256"
manifest="$third_party/README.md"
patch_file="$third_party/patches/jolt-rebase.patch"
patched_manifest="$third_party/patches/jolt-rebase.files.sha256"
cloth_patch_file="$third_party/patches/jolt-cloth.patch"
cloth_patched_manifest="$third_party/patches/jolt-cloth.files.sha256"
trace_patch_file="$third_party/patches/jolt-solver-trace.patch"
trace_patched_manifest="$third_party/patches/jolt-solver-trace.files.sha256"

fail() {
    printf '%s\n' "refresh-third-party: $*" >&2
    exit 1
}

check_sha256() {
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum --quiet -c -
    else
        shasum -a 256 --quiet -c -
    fi
}

# Staging sits outside the repository, so .gitattributes cannot stop Windows Git's autocrlf rewriting LF.
apply_patch() {
    git -c core.autocrlf=false apply "$@"
}

[ "$#" -eq 1 ] || fail "usage: $0 <component|--check>"
checksums=$(awk 'length($1) == 64 && $1 !~ /[^0-9a-f]/ && NF == 2 { print $1 "  " $2 }' "$manifest" "$jolt_manifest")
[ -n "$checksums" ] || fail "no file hashes in the manifests"

patched=$(cat "$patched_manifest" "$cloth_patched_manifest" "$trace_patched_manifest")
upstream_patched=$(printf '%s\n' "$checksums" | awk 'FILENAME != "-" { files[$2] = 1; next } $2 in files' "$patched_manifest" "$cloth_patched_manifest" "$trace_patched_manifest" -)
patch_paths=$(awk '/^\+\+\+ b\// { print substr($0, 7) }' "$patch_file" "$cloth_patch_file" "$trace_patch_file" | LC_ALL=C sort)
[ "$patch_paths" = "$(awk '{ print $2 }' "$patched_manifest" "$cloth_patched_manifest" "$trace_patched_manifest" | LC_ALL=C sort)" ] ||
    fail "Jolt patch paths differ from the post-patch inventory"

name=$1
if [ "$name" = --check ]; then
    cd "$third_party"
    expected=$(printf '%s\n' "$checksums" | awk '{ print "./" $2 }' | LC_ALL=C sort)
    actual=$(find . ! -type d ! -path './README.md' ! -path './jolt/files.sha256' -print | LC_ALL=C sort)
    [ "$expected" = "$actual" ] || fail "vendored file list differs from the manifests"
    if find . -type l -print | grep -q .; then
        fail "vendored files must not be symbolic links"
    fi
    printf '%s\n' "$checksums" | awk 'FILENAME != "-" { files[$2] = 1; next } !($2 in files)' "$patched_manifest" "$cloth_patched_manifest" "$trace_patched_manifest" - | check_sha256
    printf '%s\n' "$patched" | check_sha256

    reverse_staging=$(mktemp -d)
    trap 'rm -rf -- "$reverse_staging"' 0
    trap 'exit 1' HUP INT TERM
    while read -r digest file; do
        mkdir -p "$reverse_staging/$(dirname -- "$file")"
        cp "$file" "$reverse_staging/$file"
    done <<FILES
$patched
FILES
    (cd "$reverse_staging" && apply_patch --reverse "$patch_file" "$cloth_patch_file" "$trace_patch_file" && printf '%s\n' "$upstream_patched" | check_sha256)
    printf '%s\n' "Verified the vendored native inventory and hashes."
    exit
fi

pin=$(awk -F ' *[|] *' -v name="$name" '
    $2 == name && $4 ~ /^https:\/\/github\.com\// { print $4, $5, $7 }
' "$manifest")
[ -n "$pin" ] || fail "unknown component '$name'"
read -r repo ref archive_sha256 <<PIN
$pin
PIN
if [ "$name" = jolt ]; then
    archive_sha256=$(awk '$1 == "#" && $2 == "Archive" && $3 == "SHA-256" { print $4 }' "$jolt_manifest")
fi
[ "${#archive_sha256}" -eq 64 ] || fail "missing archive hash for '$name'"
selected=$(printf '%s\n' "$checksums" | awk -v prefix="$name/" 'index($2, prefix) == 1')
[ -n "$selected" ] || fail "no file hashes for '$name'"

staging=$(mktemp -d)
trap 'rm -rf -- "$staging"' 0
trap 'exit 1' HUP INT TERM
cd "$staging"
curl --proto '=https' --proto-redir '=https' --fail --silent --show-error --location \
    "https://codeload.github.com/${repo#https://github.com/}/tar.gz/$ref" -o source.tar.gz
printf '%s  %s\n' "$archive_sha256" source.tar.gz | check_sha256
tar -tzf source.tar.gz > archive-files
IFS= read -r root < archive-files
case "$root" in
    */) ;;
    *) fail "expected a top-level directory in the archive" ;;
esac

set --
while read -r digest file; do
    set -- "$@" "$root${file#*/}"
done <<FILES
$selected
FILES
mkdir "$name"
tar -xzf source.tar.gz -C "$name" --strip-components 1 "$@"
printf '%s\n' "$selected" | check_sha256
if [ "$name" = jolt ]; then
    apply_patch "$patch_file" "$cloth_patch_file" "$trace_patch_file"
    printf '%s\n' "$patched" | check_sha256
fi

mkdir -p "$third_party/$name"
cp -R "$name/." "$third_party/$name/"
printf '%s\n' "Verified the $name archive and refreshed its selected files."
