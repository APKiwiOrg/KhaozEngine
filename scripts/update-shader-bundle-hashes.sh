#!/bin/sh
# Records each embedded bundle digest and each family's payload hashes for CI. Run it after the
# goldens pass on all three backends and read the diff for any changed program, stage and payload.
set -eu
root=$(cd "$(dirname "$0")/.." && pwd)
project="$root/KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj"
library=$(cd "$root" && sh scripts/resolve-release-test-stage.sh "$project" "$@")
if [ -n "$library" ]; then
  set -- "$@" "-p:KhaozNativeLibPath=$library" -p:KhaozNativeLibraryOnly=true
fi
KE_UPDATE_SHADER_BUNDLE_HASHES=1 dotnet test "$project" -c Release \
    --filter "FullyQualifiedName~ShaderBundleHashTests" "$@"
git -C "$root" status --short --untracked-files=all -- KhaozEngine.Render.Tests/Gpu/shader-bundle-hashes
