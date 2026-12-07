#!/usr/bin/env bash
set -euo pipefail

out=${1:?Pass the evidence and scratch directory}
version=${2:?Pass the current engine version}
out=$(cd "$out" && pwd -P)
feed="$out/feed"
proof="$out/evidence"
package="$feed/KhaozEngine.Native.$version.nupkg"
mkdir -p local-feed "$out/consumer"
export KHAOZENGINE_FEED="$feed"
dotnet build KhaozEngine.Gpu.Metal -c Release
for name in KhaozEngine.Diagnostics KhaozEngine.Primitives KhaozEngine.Gpu KhaozEngine.Gpu.Metal; do
    dotnet pack "$name/$name.csproj" -c Release --no-build -o "$feed"
done

python3 -B - "$feed" "$version" "$proof" <<'PY'
import hashlib
import json
import sys
from pathlib import Path
import xml.etree.ElementTree as ET
from zipfile import ZipFile

feed, version, proof = Path(sys.argv[1]), sys.argv[2], Path(sys.argv[3])
qualified = json.loads((proof / "qualification.json").read_text())
native = feed / f"KhaozEngine.Native.{version}.nupkg"
metal = feed / f"KhaozEngine.Gpu.Metal.{version}.nupkg"
packages = {path.name: hashlib.sha256(path.read_bytes()).hexdigest() for path in sorted(feed.glob("*.nupkg"))}
if qualified["producer"]["package"] != {"name": native.name, "sha256": packages[native.name]}:
    raise ValueError("Native nupkg differs from the qualified producer")
with ZipFile(metal) as archive:
    nuspec = ET.fromstring(archive.read("KhaozEngine.Gpu.Metal.nuspec"))
    pins = [item.attrib["version"] for item in nuspec.findall(".//{*}dependency")
            if item.attrib["id"] == "KhaozEngine.Native"]
    if pins != [f"[{version}]"] or any(name.startswith("runtimes/") for name in archive.namelist()):
        raise ValueError("Metal nupkg must use the exact qualified Native package")
(proof / "packages.json").write_text(json.dumps(packages, indent=2) + "\n")
PY

cp scripts/metal-packed-smoke/Program.cs "$out/consumer/"
cp scripts/metal-packed-smoke/Smoke.csproj.in "$out/consumer/Smoke.csproj"
cat > "$out/consumer/NuGet.Config" <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="Qualification" value="../feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="Qualification"><package pattern="KhaozEngine.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
export NUGET_PACKAGES="$out/consumer-cache"
consumer="$out/consumer/Smoke.csproj"
dotnet restore "$consumer" --runtime osx-arm64 --configfile "$out/consumer/NuGet.Config" -p:KhaozEngineVersion="$version"
dotnet publish "$consumer" -c Release -r osx-arm64 --self-contained false --no-restore \
    -p:KhaozEngineVersion="$version" -o "$out/app"
unzip -p "$package" THIRD-PARTY-NOTICES.txt > "$proof/THIRD-PARTY-NOTICES.txt"
cmp "$proof/THIRD-PARTY-NOTICES.txt" "$out/app/THIRD-PARTY-NOTICES.txt"
unzipped="$out/package-image.dylib"
unzip -p "$package" runtimes/osx-arm64/native/libkhaoz_native.dylib > "$unzipped"
cmp "$unzipped" "$out/app/libkhaoz_native.dylib"
unset MTL_SHADER_VALIDATION MTL_CAPTURE_ENABLED KE_METAL_DEVICE
(
    cd "$out/consumer"
    MTL_DEBUG_LAYER=1 "$out/app/KhaozEngine.Render.Tests" "$proof/qualification.json" "$proof/draw.json"
)
cat "$proof/draw.json"
