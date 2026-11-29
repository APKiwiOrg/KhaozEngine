#!/bin/sh
# Records each embedded bundle digest and each family's payload hashes for CI. Run it after the
# goldens pass on all three backends and read the diff for any changed program, stage and payload.
set -eu
root=$(cd "$(dirname "$0")/.." && pwd)
KE_UPDATE_SHADER_BUNDLE_HASHES=1 dotnet test "$root/KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj" -c Release \
    --filter "FullyQualifiedName~ShaderBundleHashTests" "$@"
git -C "$root" status --short --untracked-files=all -- KhaozEngine.Render.Tests/Gpu/shader-bundle-hashes
