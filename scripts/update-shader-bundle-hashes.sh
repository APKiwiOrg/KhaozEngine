#!/bin/sh
# Records the shader bundle hashes ShaderBundleHashTests compares on every CI host. Run it only after the
# goldens pass on all three backends, then read the diff: a moved line names the program, stage and payload.
set -eu
root=$(cd "$(dirname "$0")/.." && pwd)
KE_UPDATE_SHADER_BUNDLE_HASHES=1 dotnet test "$root/KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj" -c Release \
    --filter "FullyQualifiedName~ShaderBundleHashTests" "$@"
git -C "$root" status --short -- KhaozEngine.Render.Tests/Gpu/shader-bundle-hashes
