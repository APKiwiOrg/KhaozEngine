#!/bin/sh
# Exercises the package inventory and umbrella checks of check-doc-versions.sh against a small tree in a temp dir.
# The script reads its projects from disk, so a project git does not track yet still needs its documentation.
#
# Run it from anywhere:  sh scripts/tests/check-doc-versions.test.sh [script-path]
set -eu

here=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
SCRIPT=${1:-$here/../check-doc-versions.sh}
SCRIPT=$(CDPATH='' cd -- "$(dirname -- "$SCRIPT")" && pwd)/$(basename -- "$SCRIPT")
TMPROOT=$(mktemp -d)
trap 'rm -rf "$TMPROOT"' EXIT
OUTFILE="$TMPROOT/out"

pass=0
fail=0
ok() { pass=$((pass + 1)); echo "  ok    $1"; }
bad() { fail=$((fail + 1)); echo "  FAIL  $1"; sed 's/^/        /' "$2"; }
. "$here/tool-shims.sh"

# check <name> <expected exit> [text the output must hold]
check() {
  set +e; bash "$tree/scripts/check-doc-versions.sh" > "$OUTFILE" 2>&1; rc=$?; set -e
  if [ "$rc" = "$2" ] && grep -qF -- "${3:-}" "$OUTFILE"; then ok "$1"
  else bad "$1 (expected exit $2 and '${3:-}', got $rc)" "$OUTFILE"; fi
}

# project <dir> <project text>: a project, its README and its catalog row.
project() {
  mkdir -p "$tree/$1"
  printf '<Project>\n%s\n</Project>\n' "$2" > "$tree/$1/$(basename "$1").csproj"
  echo '# Package' > "$tree/$1/README.md"
}
row() { printf '| [%s](../%s/README.md) | A package. |\n' "$1" "$2" >> "$tree/docs/PACKAGES.md"; }
# package <PackageId>: the fields of a packable project.
package() { printf '  <PackageId>%s</PackageId>\n  <PackageReadmeFile>README.md</PackageReadmeFile>' "$1"; }

# A fresh tree per case, so no case leans on another's state.
case_no=0
fresh() {
  case_no=$((case_no + 1))
  tree="$TMPROOT/case$case_no"
  mkdir -p "$tree/scripts" "$tree/docs"
  cp "$SCRIPT" "$tree/scripts/check-doc-versions.sh"
  cp "$here/../tag-standard.sh" "$tree/scripts/"
  echo '<KhaozEngineVersion>1.2.3</KhaozEngineVersion>' > "$tree/Directory.Build.props"
  echo '<PackageReference Include="KhaozEngine.Core" Version="1.2.3" />' > "$tree/README.md"
  cp "$tree/README.md" "$tree/docs/USING-KHAOZENGINE.md"
  printf '# Changelog\n\n## 1.2.3\n' > "$tree/CHANGELOG.md"
  : > "$tree/docs/PACKAGES.md"
  project KhaozEngine.Core "$(package KhaozEngine.Core)"
  row KhaozEngine.Core KhaozEngine.Core
  project native "$(package KhaozEngine.Native)"
  mv "$tree/native/native.csproj" "$tree/native/KhaozEngine.Native.csproj"
  row KhaozEngine.Native native
  project tools/Coverage.Verify "$(package KhaozEngine.Coverage)"
  row KhaozEngine.Coverage tools/Coverage.Verify
  project KhaozEngine.Core.Tests '<IsPackable>false</IsPackable>'
  for umbrella in Foundation Game2D Game3D Server; do
    project "KhaozEngine.$umbrella" "$(package "KhaozEngine.$umbrella")
<ProjectReference Include=\"../KhaozEngine.Core/KhaozEngine.Core.csproj\" />"
    row "KhaozEngine.$umbrella" "KhaozEngine.$umbrella"
    printf 'Pulls in:\n\n- `KhaozEngine.Core`\n' > "$tree/KhaozEngine.$umbrella/README.md"
  done
}

fresh; check documented_tree_passes 0
fails_with_every_tool doc-versions bash "$tree/scripts/check-doc-versions.sh"
fresh; echo '## 1.2.2' > "$tree/CHANGELOG.md"; check stale_changelog_fails 1 'FAIL  CHANGELOG.md'
fresh; sed 's/1.2.3/1.2.2/' "$tree/README.md" > "$tree/docs/USING-KHAOZENGINE.md"
check stale_example_fails 1 'FAIL  docs/USING-KHAOZENGINE.md'

fresh; project KhaozEngine.New "$(package KhaozEngine.New)"
check project_without_a_row_fails 1 '[KhaozEngine.New](../KhaozEngine.New/README.md)'
row KhaozEngine.New KhaozEngine.New; check project_with_a_row_passes 0
# A row for the folder's name does not document a package that has a name of its own.
project KhaozEngine.New "$(package KhaozEngine.Named)"
check package_id_names_the_row 1 '[KhaozEngine.Named](../KhaozEngine.New/README.md)'

fresh; project KhaozEngine.Core '<PackageReadmeFile>README.md</PackageReadmeFile>'
check project_without_an_id_takes_its_folder_name 0

fresh; printf 'Caf\351\n' >> "$tree/README.md"; printf '<!-- Caf\351 -->\n' >> "$tree/KhaozEngine.Core/KhaozEngine.Core.csproj"
export LC_ALL=C.UTF-8; check text_in_another_encoding_passes 0; unset LC_ALL

fresh; project KhaozEngine.Core '<PackageId>KhaozEngine.Core</PackageId>'; check project_without_a_readme_field_fails 1 'FAIL  KhaozEngine.Core:'
fresh; rm "$tree/native/README.md"; check project_without_a_readme_fails 1 'FAIL  native:'
fresh; row KhaozEngine.Gone KhaozEngine.Gone; check row_without_a_project_fails 1 '[KhaozEngine.Gone]'
fresh; row KhaozEngine.Core.Tests KhaozEngine.Core.Tests; check row_for_a_test_project_fails 1 '[KhaozEngine.Core.Tests]'
fresh; row KhaozEngine.Core KhaozEngine.Core; check second_row_fails 1 'KhaozEngine.Core has more than one'
fresh; printf 'Pulls in:\n\n- `KhaozEngine.Core.Extra`\n' > "$tree/KhaozEngine.Server/README.md"
check umbrella_without_its_member_fails 1 'FAIL  KhaozEngine.Server/README.md'

echo ""
echo "passed: $pass   failed: $fail"
[ "$fail" -eq 0 ]
