"""Build a relocatable Windows player from the Showcase head and qualified packages."""

import hashlib
import json
from pathlib import Path
import shutil
import subprocess
from xml.etree import ElementTree as ET
from zipfile import ZipFile

from packed_gpu_assets import (DIRECT_PACKAGES, NATIVE, NOTICE_FILE, check_hash, check_restore_origin,
                               contained_file, read_feed, read_json, require, resolve_assets, sha256, write_restore_config)
from packed_gpu_golden_build import (BUILD_PROPS, PROJECTS, QUALIFICATION, REFERENCE_TARGETS,
                                     check_compile_references, package_assemblies, write_json)
from packed_gpu_receipt import check_native_publish
from packed_gpu_workspace import ROOT, find_sdk, sdk_run, workspace

RID = "win-x64"
APP = "KhaozEngine.Showcase"
ANALYZER = "KhaozEngine.Localization.Analyzers"
ICON = "art-assets/icon/generated/windowicon/icon_256.png"
SCHEMA = "KhaozEngine.MapDoc/mapdoc.schema.json"
PRIVATE = ROOT / "scripts/packed-showcase"
PROBE = ROOT / "native/probes/window-system/managed-shared"
TARGETS = REFERENCE_TARGETS.replace("</Target>", """
    <GetFileHash Files="@(Analyzer)" Algorithm="SHA256">
      <Output TaskParameter="Items" ItemName="_CompilerAnalyzers" />
    </GetFileHash>
    <WriteLinesToFile File="$(IntermediateOutputPath)packed-analyzers.txt"
                      Lines="@(_CompilerAnalyzers->'%(FullPath)|%(FileHash)')" Overwrite="true" />
  </Target>""")


def prepare(work, feed, sdk, version):
    directory = work / "consumer"
    paths = [APP, ICON, SCHEMA, str(PROJECTS[QUALIFICATION].parent), "Directory.Packages.props"]
    tracked = subprocess.check_output(["git", "ls-files", "-z", "--", *paths], cwd=ROOT)
    for relative in filter(None, tracked.decode().split("\0")):
        destination = directory / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / relative, destination)
    write_json(directory / "global.json", {"sdk": {"version": sdk, "rollForward": "disable"}})
    (directory / "Directory.Build.props").write_text(BUILD_PROPS, encoding="utf-8")
    (directory / "Directory.Build.targets").write_text(TARGETS, encoding="utf-8")
    config = directory / "NuGet.Config"
    write_restore_config(config, feed)

    app = directory / APP / f"{APP}.csproj"
    helper = directory / PROJECTS[QUALIFICATION]
    for path in (*PRIVATE.glob("*.cs"), ROOT / "native/gpu-smoke/startup/PackedWindowsVulkan.cs",
                 PROBE / "PlatformWindow.cs", PROBE / "WindowRoute.cs"):
        shutil.copyfile(path, helper.parent / path.name)
    helper_xml = ET.parse(helper)
    properties = helper_xml.find("PropertyGroup")
    properties.remove(properties.find("IsAotCompatible"))
    ET.SubElement(properties, "DefineConstants").text = "$(DefineConstants);PACKED_GPU_SMOKE"
    for group in helper_xml.findall("ItemGroup[@Condition]"):
        helper_xml.getroot().remove(group)
    helper_deps = {*DIRECT_PACKAGES, "KhaozEngine.Render2D", "KhaozEngine.Render3D"}
    group = ET.SubElement(helper_xml.getroot(), "ItemGroup")
    for name in sorted(helper_deps):
        ET.SubElement(group, "PackageReference", Include=name)
    helper_xml.write(helper, encoding="utf-8")

    head = ET.parse(app)
    properties = head.find("PropertyGroup")
    properties.remove(properties.find("KhaozStageNativeAssets"))
    # A window program has no console until the engine starts, so a start that is refused before would say nothing.
    properties.find("OutputType").text = "Exe"
    ET.SubElement(properties, "DefineConstants").text = "$(DefineConstants);PACKED_SHOWCASE"
    ET.SubElement(properties, "EmitCompilerGeneratedFiles").text = "true"
    dependencies = set(DIRECT_PACKAGES)
    for group in head.findall("ItemGroup"):
        for item in group.findall("CompilerVisibleItemMetadata"):
            group.remove(item)
        for item in group.findall("ProjectReference"):
            dependencies.add(Path(item.get("Include")).stem)
            group.remove(item)
    group = ET.SubElement(head.getroot(), "ItemGroup")
    ET.SubElement(group, "ProjectReference", Include="../" + PROJECTS[QUALIFICATION].as_posix())
    for name in sorted(dependencies):
        ET.SubElement(group, "PackageReference", Include=name)
    head.write(app, encoding="utf-8")
    props = directory / "Directory.Packages.props"
    pins = ET.parse(props)
    group = ET.SubElement(pins.getroot(), "ItemGroup")
    for name in sorted(dependencies | helper_deps):
        ET.SubElement(group, "PackageVersion", Include=name, Version=f"[{version}]")
    pins.write(props, encoding="utf-8")
    return {APP: (app, dependencies, [helper]), QUALIFICATION: (helper, helper_deps, [])}, config


def check_analyzer(app, cache, version):
    package = cache / ANALYZER.lower() / version
    member = f"analyzers/dotnet/cs/{ANALYZER}.dll"
    with ZipFile(package / f"{ANALYZER.lower()}.{version}.nupkg") as archive:
        digest = hashlib.sha256(archive.read(member)).hexdigest()
    analyzer = contained_file(package, member)
    check_hash(analyzer, digest, "ANALYZER_HASH")
    lines = (app.parent / f"obj/Release/net10.0/{RID}/packed-analyzers.txt").read_text(encoding="utf-8-sig")
    actual = [(Path(path), value.lower()) for path, value in (line.rsplit("|", 1) for line in lines.splitlines())
              if Path(path).name.lower().startswith("khaozengine.")]
    require(actual == [(analyzer, digest)], "ANALYZER_ORIGIN", actual=str(actual))
    generated = [path for path in (app.parent / "obj").rglob("*.g.cs")
                 if "class ShowcaseStrings" in path.read_text(encoding="utf-8-sig")]
    require(len(generated) == 1, "GENERATED_STRINGS", paths=list(map(str, generated)))
    return {"analyzer": str(analyzer), "sha256": digest, "generated": sha256(generated[0])}


def check_publish(output, app, resolved, version, digest):
    native = resolved[f"{NATIVE}/{version}"]
    image = check_native_publish(output, RID, digest, native[NOTICE_FILE]["sha256"])
    require(native[f"runtimes/{RID}/native/{image.name}"]["sha256"] == digest, "NATIVE_HASH", path=str(image))
    assemblies = package_assemblies(resolved, output)
    for name in (APP, QUALIFICATION):
        require(name not in assemblies, "PROJECT_REFERENCE", assembly=name)
        assemblies[name] = {"Sha256": sha256(contained_file(output, name + ".dll"))}
    expected = {name + ".dll": record["Sha256"] for name, record in assemblies.items()}
    actual = {path.relative_to(output).as_posix() for path in output.rglob("*.dll")
              if path.name.casefold().startswith("khaozengine.")}
    require(actual == expected.keys(), "MANAGED_INVENTORY", actual=sorted(actual))
    deps = read_json(output / f"{APP}.deps.json")
    target = deps["targets"][deps["runtimeTarget"]["name"]]
    for name in set(assemblies) - {APP, QUALIFICATION}:
        key = f"{name}/{version}"
        require(deps["libraries"].get(key, {}).get("type") == "package"
                and any(Path(item).name == name + ".dll" for item in target[key]["runtime"]),
                "DEPS_PACKAGE", package=key)
    require(RID in deps["runtimeTarget"]["name"] and "native" in target[f"{NATIVE}/{version}"],
            "DEPS_RID", rid=RID)
    for path in (app.parent / "assets").rglob("*"):
        if path.is_file() and path.relative_to(app.parent).parts[1] in {"props", "character", "buildings", "maps", "dungeon"}:
            check_hash(contained_file(output, path.relative_to(app.parent).as_posix()), sha256(path), "ROOM_ASSET")
    for name, origin in (("assets/icon.png", ICON), ("assets/maps/schemas/mapdoc.schema.json", SCHEMA)):
        check_hash(contained_file(output, name), sha256(ROOT / origin), "ROOM_ASSET")
    for name in (f"{APP}.exe", "coreclr.dll", "clrjit.dll", "hostfxr.dll", "hostpolicy.dll"):
        contained_file(output, name)
    return expected, image.relative_to(output).as_posix()


def build(work, feed, manifest_hash, dotnet):
    check_hash(feed / "manifest.json", manifest_hash, "FEED_MANIFEST_HASH")
    manifest, packages, digest = read_feed(feed, feed / "manifest.json", RID)
    version = manifest["version"]
    workspace(work, feed)
    graph, config = prepare(work, feed, find_sdk(dotnet, None, work), version)
    app = graph[APP][0]
    common = [app, "-p:RuntimeIdentifier=" + RID, "-p:SelfContained=true", "-p:Configuration=Release", "-m:1"]
    cache, output, evidence = work / "cache", work / "player", work / "evidence"
    sdk_run(dotnet, ["restore", *common, "--configfile", config, "--no-http-cache", "--packages", cache],
            app, work, "restore")
    assets, resolved = {}, {}
    for name, (project, direct, references) in graph.items():
        assets[name] = data = read_json(project.parent / "obj/project.assets.json")
        check_restore_origin(data, project, cache, config, feed, version,
                             source_projects=references, direct_packages=direct)
        resolved[name] = resolve_assets(data, cache, feed, packages, version, RID, required_packages=direct,
                                        source_projects={QUALIFICATION: graph[QUALIFICATION][0]})
    write_json(evidence / "restore.json", resolved)
    sdk_run(dotnet, ["build", *common, "--no-restore"], app, work, "build")
    compile_proof = {name: check_compile_references(project, assets[name], resolved[name],
                                                     rid=RID if name == APP else None, sources=[ref.stem for ref in references])
                     for name, (project, _, references) in graph.items()}
    compile_proof[ANALYZER] = check_analyzer(app, cache, version)
    write_json(evidence / "compile-references.json", compile_proof)
    sdk_run(dotnet, ["publish", *common, "--no-restore", "--no-build", "-o", output], app, work, "publish")
    managed, native = check_publish(output, app, resolved[APP], version, digest)
    package = packages[NATIVE.casefold()]
    files = {path.relative_to(output).as_posix(): sha256(path) for path in output.rglob("*") if path.is_file()}
    for name in ("manifest.json", "inventory.json", package["archive"]):
        shutil.copyfile(feed / name, output / name)
    player = dict(schema=1, commit=manifest["source"]["commit"], version=version, abi=manifest["abi"],
                  manifestSha256=manifest_hash, nativePackage=package["archive"], packageSha256=package["sha256"],
                  native=native, managed=managed, files=files)
    write_json(output / "player.json", player)
    write_json(evidence / "handoff.json", {**player, "playerSha256": sha256(output / "player.json")})
    return player
