#!/bin/sh
# Exercises the version-past-release push guard (issue #1033) against throwaway fixture repos: the leg
# in .githooks/pre-push reading tag_release_window and tag_version_bearing from scripts/tag-standard.sh.
#
# The regression it pins down: the repo refuses to TAG a taken version and to PACK one, but nothing
# refused the push that left the integration branch SITTING on one. That happened twice on 2026-09-20
# and cost a repair commit each time, because the version knob named a released version while the
# changelog entry for that version described content its tag does not carry.
#
# The allow cases matter as much as the refusal. Documentation, tooling and governance ride a released
# version without bumping it by the contributor rules, and a side branch may legitimately sit at an old
# release. A guard that refused either would be routed around with --no-verify within a day.
#
# Fixture-only by construction: every repo, remote and tag below is scratch, made with git init under
# mktemp. Nothing here reads or writes the real checkout or a real tag, and the only "origin" is a bare
# repo in the same temp dir.
#
# Run it from anywhere:  sh scripts/tests/version-push-guard.test.sh
set -eu

here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
SRC=$here/..
HOOKS=$here/../../.githooks

[ -f "$SRC/tag-standard.sh" ] || { echo "version-push-guard.test: missing $SRC/tag-standard.sh" >&2; exit 2; }
[ -f "$HOOKS/pre-push" ] || { echo "version-push-guard.test: missing $HOOKS/pre-push" >&2; exit 2; }

TMPROOT=$(mktemp -d)
trap 'rm -rf "$TMPROOT"' EXIT

pass=0
fail=0
check() { # name, expected, actual
  if [ "$2" = "$3" ]; then pass=$((pass+1)); echo "  ok    $1"
  else fail=$((fail+1)); echo "  FAIL  $1 (expected $2, got $3)"; echo "  ----- output -----"; sed 's/^/  | /' "$OUTFILE"; fi
}

. "$here/case-groups.sh"

set_version() { printf '<Project><PropertyGroup><KhaozEngineVersion>%s</KhaozEngineVersion></PropertyGroup></Project>\n' "$1" > Directory.Build.props; }

test_project=KhaozEngine.TileWorld.Netcode.Tests/KhaozEngine.TileWorld.Netcode.Tests.csproj
seed="$TMPROOT/seed"
mkdir -p "$seed/work"
(
  git init --quiet --template= --bare "$seed/origin.git"
  cd "$seed/work"
  git init --quiet --template= -b main .
  git config --local --add user.email t@example.invalid
  git config --local --add user.name test
  git config --local --add commit.gpgsign false
  git config --local --add tag.gpgsign false
  git config --local --add core.hooksPath .githooks
  git config --local --add maintenance.auto false
  mkdir -p scripts .githooks src docs tools/kit KhaozEngine.TileWorld.Netcode.Tests/TileNetcode KhaozEngine.Tests
  cp "$SRC/tag-standard.sh" scripts/tag-standard.sh
  cp "$HOOKS/pre-push" .githooks/pre-push
  chmod +x .githooks/pre-push
  # Tag parsing uses this file as the marker for the engine version knob.
  printf '#!/bin/sh\nexit 0\n' > scripts/check-doc-versions.sh
  set_version 1.0.0
  printf '<Project><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>\n' > src/Engine.csproj
  echo 'shipped' > src/Engine.cs
  echo 'notes' > docs/NOTES.md
  echo '{}' > tools/kit/package-lock.json
  printf '<Project><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></Project>\n' > "$test_project"
  printf '<Project><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>\n' > KhaozEngine.TileWorld.Netcode.Tests/packable.props
  printf '<Project><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></Project>\n' > KhaozEngine.Tests/KhaozEngine.Tests.csproj
  git add -A
  git commit --quiet -m init
  git remote add origin ../origin.git
  git push --quiet origin main
)

repo_number=0
new_repo() {
  _test_packable=${1:-false}
  repo_number=$((repo_number + 1))
  _root="$TMPROOT/repo-$group_id-$repo_number"
  cp -RP "$seed" "$_root"
  cd "$_root/work"
  [ "$_test_packable" != false ] || return 0
  case "$_test_packable" in
    unknown) _test_property='' ;;
    comment) _test_property='<!-- <IsPackable>false</IsPackable> -->' ;;
    multiline-comment) _test_property='<!--
<IsPackable>false</IsPackable>
-->' ;;
    conditional) _test_property='<IsPackable Condition="false">false</IsPackable>' ;;
    conditional-group) _test_property='</PropertyGroup><PropertyGroup Condition="false"><IsPackable>false</IsPackable>' ;;
    conflicting) _test_property='<IsPackable>false</IsPackable><IsPackable>true</IsPackable>' ;;
    mixed-conflict) _test_property='<IsPackable>false</IsPackable><ispackable>true</ispackable>' ;;
    casefold) _test_property='<ispackable>FALSE</ispackable>' ;;
    casefold-root) _test_property='</PropertyGroup><ispackable>FALSE</ispackable><PropertyGroup>' ;;
    choose) _test_property='</PropertyGroup><Choose><When Condition="&apos;$(Configuration)&apos; == &apos;Debug&apos;"><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></When></Choose><PropertyGroup>' ;;
    cdata) _test_property='<Description><![CDATA[<IsPackable>false</IsPackable>]]></Description>' ;;
    target) _test_property='</PropertyGroup><Target Name="SetPackability"><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></Target><PropertyGroup>' ;;
    import) _test_property='<IsPackable>false</IsPackable></PropertyGroup><Import Project="packable.props" /><PropertyGroup>' ;;
    root) _test_property='</PropertyGroup><IsPackable>false</IsPackable><PropertyGroup>' ;;
    item) _test_property='</PropertyGroup><ItemGroup><IsPackable>false</IsPackable></ItemGroup><PropertyGroup>' ;;
    *) _test_property="<IsPackable>$_test_packable</IsPackable>" ;;
  esac
  if [ "$_test_packable" = absent ]; then
    rm "$test_project"
  else
    printf '<Project><PropertyGroup>%s</PropertyGroup></Project>\n' "$_test_property" > "$test_project"
  fi
  git commit --quiet -am "test: set project packability"
}

push_to_fixture() {
  if git push origin "$1" > "$OUTFILE" 2>&1; then printf allowed; else printf refused; fi
}

# macOS checks each new executable on its first run, so the copied hook goes through sh.
try_push() {
  _push_ref="refs/heads/$1"
  _push_commits=$(git rev-parse "$_push_ref" "refs/remotes/origin/$1") || return 2
  { IFS= read -r _push_local && IFS= read -r _push_remote; } <<EOF
$_push_commits
EOF
  if printf '%s %s %s %s\n' "$_push_ref" "$_push_local" "$_push_ref" "$_push_remote" \
    | sh .githooks/pre-push origin ../origin.git > "$OUTFILE" 2>&1; then
    printf allowed
  else
    printf refused
  fi
}

echo "version-push-guard.test"

# --- 1. main past its own release tag, carrying shipped code: REFUSED -------------------------------
shipped_code_past_the_tag() {
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  git push --quiet origin v1.0.0 2>/dev/null
  echo 'changed' >> src/Engine.cs
  git commit --quiet -am "engine: a shipped change"
  check "code past the tag at a released version is refused" refused "$(push_to_fixture main)"
  grep -qF "already released" "$OUTFILE" && r=named || r=silent
  check "the refusal names the released version" named "$r"
}
group shipped_code_past_the_tag

# --- 2. main past the tag with documentation only: ALLOWED ------------------------------------------
documentation_past_the_tag() {
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'more notes' >> docs/NOTES.md
  git commit --quiet -am "docs: explain the thing"
  check "documentation rides a released version" allowed "$(try_push main)"
}
group documentation_past_the_tag

# --- 2b. main past the tag with a dev-tool dependency bump: ALLOWED ---------------------------------
# The shape of the dependabot fix that found this carve-out: nothing under tools/ is packable, so a
# lockfile there cannot reach the version it would otherwise be refused for failing to bump.
dev_tool_bump() {
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo '{"sharp":"0.35.4"}' > tools/kit/package-lock.json
  git commit --quiet -am "deps: patch a dev tool's dependency"
  check "a dev-tool dependency bump rides a release" allowed "$(try_push main)"
}
group dev_tool_bump

# Regression for https://github.com/APKiwiOrg/KhaozEngine/issues/1247.
# Artwork is repository content while only a proved non-packable project consumes it. References
# under tools/ deliberately bypass the ordinary package-path check, so these cases exercise the
# artwork evidence rather than merely refusing the project edit itself.
art_evidence() {
  art_case=$1
  new_repo
  mkdir -p art-assets/icon KhaozEngine.Showcase tools/art-package
  printf 'original\n' > art-assets/icon/icon.png
  cp "$SRC/../KhaozEngine.Showcase/KhaozEngine.Showcase.csproj" KhaozEngine.Showcase/
  art_reference='<Project><PropertyGroup><IsPackable>true</IsPackable><PackageIcon>../art-assets/icon/icon.png</PackageIcon></PropertyGroup></Project>'
  art_build=tools/art-package/Art.csproj
  case "$art_case" in
    props|dirty-unsafe) art_build=tools/art-package/art.props ;;
    targets) art_build=tools/art-package/art.targets ;;
    directory-props) art_build=Directory.Build.props
      art_reference='<Project><PropertyGroup><KhaozEngineVersion>1.0.0</KhaozEngineVersion><PackageIcon>art-assets/icon/icon.png</PackageIcon></PropertyGroup></Project>' ;;
    directory-targets) art_build=Directory.Build.targets ;;
    casefold) art_build=tools/art-package/Art.CSPROJ
      art_reference='<Project><ItemGroup><None Include="..\ART-ASSETS\icon\icon.png" Pack="true" /></ItemGroup></Project>' ;;
    xml-escape) art_reference='<Project><PropertyGroup><PackageIcon>../art&#45;assets/icon/icon.png</PackageIcon></PropertyGroup></Project>' ;;
    msbuild-escape) art_reference='<Project><PropertyGroup><PackageIcon>../art%2Dassets/icon/icon.png</PackageIcon></PropertyGroup></Project>' ;;
    unknown-project) art_build=KhaozEngine.Showcase/KhaozEngine.Showcase.csproj
      art_reference='<Project><PropertyGroup><PackageIcon>../art-assets/icon/icon.png</PackageIcon></PropertyGroup></Project>' ;;
  esac
  case "$art_case" in
    artwork|mixed|unknown|project-tip|dirty-safe) ;;
    *) printf '%s\n' "$art_reference" > "$art_build" ;;
  esac
  if [ "$art_case" = utf16 ]; then
    printf '\377\376' > "$TMPROOT/utf16.$group_id"
    printf '%s\n' "$art_reference" | iconv -f UTF-8 -t UTF-16LE >> "$TMPROOT/utf16.$group_id"
    mv "$TMPROOT/utf16.$group_id" "$art_build"
  fi
  git add art-assets KhaozEngine.Showcase tools/art-package Directory.Build.props
  [ ! -f Directory.Build.targets ] || git add Directory.Build.targets
  git commit --quiet -m "test: configure artwork consumers"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  printf 'updated\n' > art-assets/icon/icon.png
  case "$art_case" in
    mixed) printf 'changed\n' >> src/Engine.cs ;;
    unknown) printf 'unknown\n' > unclassified.bin; git add unclassified.bin ;;
    project-tip) printf '%s\n' "$art_reference" > "$art_build"; git add "$art_build" ;;
    project-from) git rm --quiet "$art_build" ;;
  esac
  git commit --quiet -am "test: update repository artwork"
  case "$art_case" in
    dirty-safe) printf '%s\n' "$art_reference" > src/Engine.csproj ;;
    dirty-unsafe) printf '<Project />\n' > "$art_build" ;;
  esac
  case "$art_case" in artwork|dirty-safe) expected=allowed ;; *) expected=refused ;; esac
  check "artwork with $art_case evidence is $expected" "$expected" "$(try_push main)"
}
for art_case in artwork mixed unknown project-tip project-from props targets directory-props directory-targets casefold xml-escape msbuild-escape utf16 unknown-project dirty-safe dirty-unsafe; do group art_evidence "$art_case"; done

# #1765. The distributed verifier is package content even though it stays outside the engine solution.
coverage_tool() {
  new_repo
  mkdir -p tools/Coverage.Verify
  printf '<Project><PropertyGroup><PackAsTool>true</PackAsTool></PropertyGroup></Project>\n' > tools/Coverage.Verify/Coverage.Verify.csproj
  printf 'initial\n' > tools/Coverage.Verify/Program.cs
  git add tools/Coverage.Verify
  git commit --quiet -m "tool(coverage): add verifier fixture"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  printf 'changed\n' >> tools/Coverage.Verify/Program.cs
  git commit --quiet -am "fix(coverage): update verifier fixture"
  check "distributed coverage tool changes need a version" refused "$(try_push main)"
}
group coverage_tool

# --- 2c. main past the tag with a .gitignore edit: ALLOWED ------------------------------------------
# .gitignore decides what is TRACKED, never what a package contains. This case exists because the
# guard refused its own author pushing exactly this, one commit after the tools/ carve-out.
gitignore_edit() {
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  printf '.worktrees/\n' >> .gitignore
  git add -A
  git commit --quiet -m "governance: ignore the worktree root"
  check "a gitignore edit rides a release" allowed "$(try_push main)"
}
group gitignore_edit

# --- 2c2. .gitattributes edits ride a release only when no changed pattern can reach shipped files ---
# Checkout attributes change the bytes of the files they match. The 21.19.0 LF pin on shader sources
# changed package content that way, so a pattern that can reach a packable project still needs a bump.
# This case exists because the guard refused an LF pin on a non-packable test fixture folder.
gitattributes_case() { # name, expected, baseline attributes line or '', changed attributes text
  new_repo "${5:-false}"
  if [ -n "$3" ]; then
    printf '%s\n' "$3" > .gitattributes
    git add .gitattributes
    git commit --quiet -m "governance: baseline attributes"
    git push --quiet origin main 2>/dev/null
  fi
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  printf '%s' "$4" > .gitattributes
  git add .gitattributes
  git commit --quiet -m "governance: change attributes"
  check "$1" "$2" "$(try_push main)"
}
group gitattributes_case "an LF pin on a non-packable test folder rides a release" allowed '' \
  '# Fixture goldens keep exact bytes.
KhaozEngine.TileWorld.Netcode.Tests/Fixtures/*.txt text eol=lf
'
group gitattributes_case "an anchored pin on a carved-out folder rides a release" allowed '' '/docs/** text eol=lf
'
group gitattributes_case "an LF pin on repository artwork rides a release" allowed '' 'art-assets/** text eol=lf
'
group gitattributes_case "a comment-only attributes edit rides a release" allowed '# keep' '# keep, now explained
'
group gitattributes_case "an LF pin on a packable project is refused" refused '' 'src/*.cs text eol=lf
'
group gitattributes_case "a pattern without a folder is refused" refused '' '*.cs text eol=lf
'
group gitattributes_case "a glob in the first folder is refused" refused '' '**/Fixtures/*.txt text eol=lf
'
group gitattributes_case "a quoted pattern is refused" refused '' '"src/a b.cs" text eol=lf
'
group gitattributes_case "removing a pin on a packable project is refused" refused 'src/*.cs text eol=lf' ''
group gitattributes_case "a pin on a packable test-looking project is refused" refused '' \
  'KhaozEngine.TileWorld.Netcode.Tests/Fixtures/*.txt text eol=lf
' true

# --- 2d. non-packable area and rump tests ride a release --------------------------------------------
area_test_source() {
  test_source=$1
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'test' > "$test_source"
  git add "$test_source"
  git commit --quiet -m "test: add a regression"
  check "$test_source rides a released version" allowed "$(try_push main)"
}
for test_source in KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs KhaozEngine.Tests/Example.cs; do group area_test_source "$test_source"; done

# A test-looking name alone proves nothing. Missing, conditional and commented properties do not
# prove that the project is non-packable either.
unproved_packability() {
  test_packable=$1
  new_repo "$test_packable"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'test' > KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git add KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git commit --quiet -m "test: add a regression"
  check "test-looking project with $test_packable packability is refused" refused "$(try_push main)"
}
for test_packable in true unknown comment multiline-comment conditional conditional-group conflicting mixed-conflict choose cdata target import root item casefold-root; do group unproved_packability "$test_packable"; done

# MSBuild property names and boolean values ignore case. XML structural names still retain it.
casefold_property() {
  new_repo casefold
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'test' > KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git add KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git commit --quiet -m "test: add a regression"
  check "lowercase property with uppercase false rides a release" allowed "$(try_push main)"
}
group casefold_property

# Shared test imports must be proved at the same commit as the owning project. The safe fixture uses
# the actual Catalog project and allocation props that exposed the false positive in PR #1548.
new_shared_repo() {
  _shared_case=$1
  new_repo
  mkdir -p KhaozEngine.Catalog.Tests/Upgrade test-shared outside
  cp "$SRC/../KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj" KhaozEngine.Catalog.Tests/
  cp "$SRC/../test-shared/AllocationMeasurement.props" test-shared/
  _shared_props=test-shared/AllocationMeasurement.props
  case "$_shared_case" in
    safe) ;;
    false) printf '<Project><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></Project>\n' > "$_shared_props" ;;
    true) printf '<Project><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>\n' > "$_shared_props" ;;
    conditional) printf '<Project><ItemGroup Condition="false"><Compile Include="test.cs" /></ItemGroup></Project>\n' > "$_shared_props" ;;
    conditional-property) printf '<Project><PropertyGroup><IsPackable Condition="false">false</IsPackable></PropertyGroup></Project>\n' > "$_shared_props" ;;
    nested-import) printf '<Project><Import Project="safe.props" /></Project>\n' > "$_shared_props" ;;
    choose) printf '<Project><Choose><When Condition="false"><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></When></Choose></Project>\n' > "$_shared_props" ;;
    target) printf '<Project><Target Name="Pack" /></Project>\n' > "$_shared_props" ;;
    cdata) printf '<Project><PropertyGroup><IsPackable><![CDATA[false]]></IsPackable></PropertyGroup></Project>\n' > "$_shared_props" ;;
    sdk) printf '<Project><Sdk Name="Example.Sdk" /></Project>\n' > "$_shared_props" ;;
    sdk-attribute) printf '<Project Sdk="Example.Sdk" />\n' > "$_shared_props" ;;
    package-property) printf '<Project><PropertyGroup><GeneratePackageOnBuild>true</GeneratePackageOnBuild></PropertyGroup></Project>\n' > "$_shared_props" ;;
    package-content) printf '<Project><ItemGroup><Content Include="payload" Pack="true" /></ItemGroup></Project>\n' > "$_shared_props" ;;
    compile-pack) printf '<Project><ItemGroup><Compile Include="test.cs" Pack="true" /></ItemGroup></Project>\n' > "$_shared_props" ;;
    pack-metadata) printf '<Project><ItemGroup><Compile Include="test.cs"><Pack>true</Pack></Compile></ItemGroup></Project>\n' > "$_shared_props" ;;
    malformed) printf '<Project><ItemGroup><Compile Include="test.cs" /></Project>\n' > "$_shared_props" ;;
    missing) rm "$_shared_props" ;;
    outside|escape)
      cp "$_shared_props" outside/safe.props
      case "$_shared_case" in outside) _shared_path='../outside/safe.props' ;; escape) _shared_path='../test-shared/../outside/safe.props' ;; esac
      sed "s#../test-shared/AllocationMeasurement.props#$_shared_path#" KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj > "$TMPROOT/project.$group_id"
      mv "$TMPROOT/project.$group_id" KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj ;;
    normalized)
      sed 's#../test-shared/AllocationMeasurement.props#../test-shared/./AllocationMeasurement.props#' KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj > "$TMPROOT/project.$group_id"
      mv "$TMPROOT/project.$group_id" KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj ;;
    conditional-import)
      sed 's#<Import Project=#<Import Condition="false" Project=#' KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj > "$TMPROOT/project.$group_id"
      mv "$TMPROOT/project.$group_id" KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj ;;
    symlink)
      cp "$_shared_props" outside/safe.props
      rm "$_shared_props"
      ln -s ../outside/safe.props "$_shared_props" ;;
  esac
  printf '<Project />\n' > test-shared/safe.props
  git add -A
  git commit --quiet -m "test: configure shared test imports"
}

shared_props() {
  shared_case=$1
  new_shared_repo "$shared_case"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'test' > KhaozEngine.Catalog.Tests/Upgrade/Example.cs
  git add KhaozEngine.Catalog.Tests/Upgrade/Example.cs
  git commit --quiet -m "test: add a catalog regression"
  case "$shared_case" in safe|false|normalized) expected=allowed ;; *) expected=refused ;; esac
  check "Catalog tests with $shared_case shared props are $expected" "$expected" "$(try_push main)"
}
for shared_case in safe false normalized true conditional conditional-property nested-import choose target cdata sdk sdk-attribute package-property package-content compile-pack pack-metadata malformed missing outside escape conditional-import symlink; do group shared_props "$shared_case"; done

# Neither a dirty import nor a safer import at the new endpoint may hide the committed packability.
dirty_shared_props() {
  shared_case=$1
  new_shared_repo "$shared_case"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'test' > KhaozEngine.Catalog.Tests/Upgrade/Example.cs
  git add KhaozEngine.Catalog.Tests/Upgrade/Example.cs
  git commit --quiet -m "test: add a catalog regression"
  case "$shared_case" in
    safe) dirty_packable=true; expected=allowed ;;
    true) dirty_packable=false; expected=refused ;;
  esac
  printf '<Project><PropertyGroup><IsPackable>%s</IsPackable></PropertyGroup></Project>\n' "$dirty_packable" > test-shared/AllocationMeasurement.props
  check "committed $shared_case props override dirty $dirty_packable" "$expected" "$(try_push main)"
  if [ "$shared_case" = true ]; then
    sed 's#AllocationMeasurement.props#safe.props#' KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj > "$TMPROOT/project.$group_id"
    mv "$TMPROOT/project.$group_id" KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj
    git add KhaozEngine.Catalog.Tests/KhaozEngine.Catalog.Tests.csproj
    git commit --quiet -m "test: switch to safe shared props"
    check "previously packable shared imports remain version-bearing" refused "$(try_push main)"
  fi
}
for shared_case in safe true; do group dirty_shared_props "$shared_case"; done

# Turning a previously packable or unknown project into tests still changes shipped packages.
retired_package() {
  test_packable=$1
  new_repo "$test_packable"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  printf '<Project><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></Project>\n' > KhaozEngine.TileWorld.Netcode.Tests/KhaozEngine.TileWorld.Netcode.Tests.csproj
  git commit --quiet -am "build: retire a package"
  check "changing $test_packable packability to false is refused" refused "$(try_push main)"
}
for test_packable in true unknown; do group retired_package "$test_packable"; done

# A genuinely new non-packable test project has no old package to remove.
new_test_project() {
  new_repo absent
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  printf '<Project><PropertyGroup><IsPackable>false</IsPackable></PropertyGroup></Project>\n' > KhaozEngine.TileWorld.Netcode.Tests/KhaozEngine.TileWorld.Netcode.Tests.csproj
  echo 'test' > KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git add KhaozEngine.TileWorld.Netcode.Tests/KhaozEngine.TileWorld.Netcode.Tests.csproj KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git commit --quiet -m "test: add a non-packable test project"
  check "a new non-packable test project rides a release" allowed "$(try_push main)"
}
group new_test_project

# The push names a commit. A dirty project declaration cannot change that commit's classification.
dirty_declaration() {
  test_packable=$1
  new_repo "$test_packable"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'test' > KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git add KhaozEngine.TileWorld.Netcode.Tests/TileNetcode/Example.cs
  git commit --quiet -m "test: add a regression"
  case "$test_packable" in
    false) dirty_packable=true; expected=allowed ;;
    true) dirty_packable=false; expected=refused ;;
  esac
  printf '<Project><PropertyGroup><IsPackable>%s</IsPackable></PropertyGroup></Project>\n' "$dirty_packable" > KhaozEngine.TileWorld.Netcode.Tests/KhaozEngine.TileWorld.Netcode.Tests.csproj
  check "committed $test_packable packability overrides dirty $dirty_packable" "$expected" "$(try_push main)"
}
for test_packable in false true; do group dirty_declaration "$test_packable"; done

# --- 3. main sitting exactly at the tag: ALLOWED ----------------------------------------------------
at_the_tag() {
  new_repo
  echo 'changed' >> src/Engine.cs
  git commit --quiet -am "engine: a shipped change"
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  check "the release commit itself pushes" allowed "$(push_to_fixture main)"
}
group at_the_tag

# --- 4. version bumped past the release: ALLOWED ----------------------------------------------------
bumped_version() {
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'changed' >> src/Engine.cs
  set_version 1.1.0
  git commit --quiet -am "engine(1.1.0): a shipped change on a fresh version"
  check "a bumped version pushes" allowed "$(push_to_fixture main)"
}
group bumped_version

# --- 5. a side branch may sit at a released version: ALLOWED ----------------------------------------
side_branch() {
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  git checkout --quiet -b fix/control-harness
  echo 'changed' >> src/Engine.cs
  git commit --quiet -am "engine: a pinned control harness"
  check "a side branch at a released version pushes" allowed "$(push_to_fixture fix/control-harness)"
}
group side_branch

# --- 6. every ref of one push is judged --------------------------------------------------------------
later_ref() {
  new_repo
  git tag -a v1.0.0 -m "release(1.0.0): first" >/dev/null 2>&1
  echo 'changed' >> src/Engine.cs
  git commit --quiet -am "engine: a shipped change"
  # A sourced library that reads standard input must not take the ref lines with it.
  echo 'cat > /dev/null' >> scripts/tag-standard.sh
  head=$(git rev-parse HEAD)
  base=$(git rev-parse refs/remotes/origin/main)
  if printf 'refs/heads/fix/first %s refs/heads/fix/first %040d\nrefs/heads/main %s refs/heads/main %s\n' \
    "$head" 0 "$head" "$base" | sh .githooks/pre-push origin ../origin.git > "$OUTFILE" 2>&1; then
    r=allowed
  else
    r=refused
  fi
  check "a later ref of the same push is still judged" refused "$r"
}
group later_ref

groups_wait
groups_summary
