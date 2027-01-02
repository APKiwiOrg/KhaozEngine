"""Compile the Render golden host against the isolated qualified feed."""

import json
from pathlib import Path
import shutil
import subprocess
import xml.etree.ElementTree as ET

from packed_gpu_assets import (DIRECT_PACKAGES, LIBRARIES, NATIVE, check_hash, check_restore_origin, contained_file,
                               read_json, require, resolve_assets, sha256, write_restore_config)
from packed_gpu_workspace import ROOT, find_sdk, sdk_run

RENDER = "KhaozEngine.Render.Tests"
QUALIFICATION = "KhaozEngine.Gpu.Qualification"
PROJECTS = {
    name: Path(name) / f"{name}.csproj" for name in (
        RENDER, "KhaozEngine.TestSupport", "KhaozEngine.TestSupport.Gpu",
        "KhaozEngine.TestSupport.Native", "KhaozEngine.TestSupport.Windowing")
}
PROJECTS[QUALIFICATION] = Path("native/gpu-smoke/qualification") / f"{QUALIFICATION}.csproj"
FIXTURES = ("khaoz.shaders.json", "reference-shader-dependencies.json")
REQUIRED_PACKAGES = (*DIRECT_PACKAGES, "KhaozEngine.Render3D", "KhaozEngine.Gpu")
SOURCE_INPUTS = (
    "test-shared", "KhaozEngine.MapDoc.Tests/Foliage/FarFoliageGenerationFixtures.cs",
    "KhaozEngine.MapDoc.Tests/Scene", "KhaozEngine.MapDoc.Tests/Interiors/MapMembershipCompactInventory.cs",
    "native/probes/window-system/managed", "native/probes/window-system/managed-shared",
    "docs/examples/EquipmentCoverageConsumer.cs",
    "KhaozEngine.Showcase/assets/dungeon", "Directory.Packages.props",
    "KhaozEngine.WorldData.Tests/Tiles/Oracle/CoverSampleOracle.cs",
    "KhaozEngine.WorldData.Tests/Tiles/Oracle/CoverBatchOracle.cs",
    "KhaozEngine.WorldData.Tests/Tiles/Oracle/InteriorFillOracle.cs",
    "KhaozEngine.WorldData.Tests/Tiles/Oracle/TileWorldInteriors.cs",
    "KhaozEngine.WorldData.Tests/Tiles/Oracle/TileInteriorRoofSamples.cs",
    "KhaozEngine.WorldData.Tests/Tiles/Oracle/TileInteriorInputs.cs",
    "KhaozEngine.WorldData.Tests/Map/MapScenesPart.cs",
    "KhaozEngine.WorldData.Tests/Map/MapScenesUnionAssets.cs",
    "KhaozEngine.WorldData.Tests/Map/MapScenesWindow.cs",
    "KhaozEngine.WorldData.Tests/Map/MapScenesWriter.cs",
    "native/tests/fixtures/map/paint-search/*",
    "native/tests/fixtures/map/placement-cell-*", "native/tests/fixtures/map/plant-chunk-*",
    "native/tests/fixtures/map/terrain-*",
    "scripts/processor-facts.cs",
    "scripts/windows-vulkan-leg-driver.json",
)
BUILD_PROPS = """<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <LangVersion>latest</LangVersion>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
</Project>
"""
REFERENCE_TARGETS = """<Project>
  <Target Name="RecordPackedGoldenReferences" BeforeTargets="CoreCompile">
    <WriteLinesToFile File="$(IntermediateOutputPath)packed-references.txt"
                      Lines="@(ReferencePath->'%(FullPath)')" Overwrite="true" />
    <GetFileHash Files="@(ReferencePathWithRefAssemblies)" Algorithm="SHA256">
      <Output TaskParameter="Items" ItemName="_PackedGoldenCompilerReferences" />
    </GetFileHash>
    <WriteLinesToFile File="$(IntermediateOutputPath)packed-compiler-references.txt"
                      Lines="@(_PackedGoldenCompilerReferences->'%(FullPath)|%(FileHash)')" Overwrite="true" />
  </Target>
</Project>
"""


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def copy_inputs(destination):
    paths = [str(project.parent) for project in PROJECTS.values()]
    tracked = subprocess.check_output(["git", "ls-files", "-z", "--", *paths, *SOURCE_INPUTS], cwd=ROOT)
    for file in filter(None, tracked.decode("utf-8").split("\0")):
        path = Path(file)
        if path.parts[:3] == (RENDER, "Gpu", "measurements"):
            continue
        output = destination / path
        output.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / path, output)


def configure_render(project, fixtures, directory):
    for target in list(project.findall("Import")):
        if Path(target.get("Project")).name in {
            "StageNativeTestAssets.targets", "PointShadowOracle.targets", "RenderShaderFixtures.targets"
        }:
            project.remove(target)
    for group in project.findall("ItemGroup"):
        for entry in list(group):
            if entry.tag.startswith("RenderShader"):
                group.remove(entry)
    items = ET.SubElement(project, "ItemGroup")
    ET.SubElement(items, "Compile", Remove="Snapshot/DiffCommandsTests.cs;Gpu/SnapshotHarnessGpuTests.cs")
    shutil.copyfile(ROOT / "scripts/PackedGoldenTestIdentity.cs", directory / "PackedGoldenTestIdentity.cs")
    for name in FIXTURES:
        shutil.copyfile(contained_file(fixtures, name), directory / name)
        ET.SubElement(items, "EmbeddedResource", Include=name, LogicalName=f"{RENDER}.{name}", WithCulture="false")


def rewrite_project(file, name, destination, fixtures, packages):
    project = ET.parse(file).getroot()
    direct, source = set(), set()
    for group in project.findall("ItemGroup"):
        if name == QUALIFICATION and group.get("Condition"):
            project.remove(group)
            continue
        for reference in group.findall("ProjectReference"):
            target = (file.parent / reference.get("Include")).resolve()
            if target in (destination / path for path in PROJECTS.values()):
                source.add(target)
                continue
            group.remove(reference)
            if target == destination / "SnapshotTool/SnapshotTool.csproj" and name == RENDER:
                continue
            require(target.stem.casefold() in packages, "MANIFEST_PACKAGE", package=target.stem)
            ET.SubElement(group, "PackageReference", Include=target.stem)
            direct.add(target.stem)
    if name == QUALIFICATION:
        direct.update(DIRECT_PACKAGES)
        group = ET.SubElement(project, "ItemGroup")
        for package in DIRECT_PACKAGES:
            ET.SubElement(group, "PackageReference", Include=package)
    if name == RENDER:
        configure_render(project, fixtures, file.parent)
    ET.ElementTree(project).write(file, encoding="utf-8")
    return direct, source


def prepare(work, feed, fixtures, sdk_version, packages, version):
    destination = work / "tests"
    destination.mkdir()
    copy_inputs(destination)
    (destination / "Directory.Build.props").write_text(BUILD_PROPS, encoding="utf-8")
    (destination / "Directory.Build.targets").write_text(REFERENCE_TARGETS, encoding="utf-8")
    (destination / "global.json").write_text(json.dumps({"sdk": {"version": sdk_version, "rollForward": "disable"}}),
                                             encoding="utf-8")
    projects = {name: destination / path for name, path in PROJECTS.items()}
    graph = {name: rewrite_project(file, name, destination, fixtures, packages) for name, file in projects.items()}
    package_props = destination / "Directory.Packages.props"
    pins = ET.parse(package_props)
    group = ET.SubElement(pins.getroot(), "ItemGroup")
    for package in sorted(set().union(*(direct for direct, _ in graph.values()))):
        ET.SubElement(group, "PackageVersion", Include=package, Version=f"[{version}]")
    pins.write(package_props, encoding="utf-8")
    config = destination / "NuGet.Config"
    write_restore_config(config, feed)
    return projects, graph, config


def package_assemblies(resolved, output):
    assemblies = {}
    for package, paths in resolved.items():
        if not package.casefold().startswith("khaozengine."):
            continue
        for member, asset in paths.items():
            if not (asset["publish"] and member.startswith("lib/") and member.endswith(".dll")):
                continue
            name = Path(member).stem
            require(name not in assemblies, "MANAGED_DUPLICATE", assembly=name)
            installed = contained_file(output, f"{name}.dll")
            check_hash(installed, asset["sha256"], "MANAGED_HASH")
            assemblies[name] = {"Path": str(installed), "Sha256": asset["sha256"], "Cache": asset["path"]}
    for name in REQUIRED_PACKAGES:
        require(name in assemblies, "MANAGED_MISSING", assembly=name)
    return assemblies


def verify_reference_paths(project, expected, paths, stage, sources):
    source = {name.casefold() for name in sources}
    actual = {path for path in paths if path.name.casefold().startswith("khaozengine.")
              and path.stem.casefold() not in source}
    require(actual == expected.keys(), "COMPILE_REFERENCE_ORIGIN", project=str(project), stage=stage,
            missing=sorted(map(str, expected.keys() - actual)), unexpected=sorted(map(str, actual - expected.keys())))
    return sorted(actual)


def check_compile_references(project, assets, resolved, *, rid=None, sources=PROJECTS):
    target = f"net10.0/{rid}" if rid else "net10.0"
    expected = {
        Path(resolved[package][member]["path"]): resolved[package][member]["sha256"]
        for package, entry in assets["targets"][target].items()
        if package in resolved and package.casefold().startswith("khaozengine.")
        for member in entry.get("compile", {})
        if member.endswith(".dll")
    }
    intermediate = project.parent / "obj/Release" / target
    references = (intermediate / "packed-references.txt").read_text(encoding="utf-8-sig").splitlines()
    implementations = verify_reference_paths(project, expected, map(Path, references), "implementation", sources)
    compiler = (intermediate / "packed-compiler-references.txt").read_text(encoding="utf-8-sig").splitlines()
    hashed = {}
    for line in compiler:
        path, digest = line.rsplit("|", 1)
        hashed[Path(path)] = digest.lower()
    compiler_paths = verify_reference_paths(project, expected, hashed, "compiler", sources)
    for path in compiler_paths:
        require(hashed[path] == expected[path], "COMPILE_REFERENCE_HASH", project=str(project), path=str(path),
                expected=expected[path], actual=hashed[path])
    return {"implementations": list(map(str, implementations)),
            "compiler": {str(path): hashed[path] for path in compiler_paths}}


def build(work, feed, manifest, packages, digest, rid, fixtures, dotnet):
    version = manifest["version"]
    projects, graph, config = prepare(work, feed, fixtures, find_sdk(dotnet, None, work), packages, version)
    project = projects[RENDER]
    cache = work / "cache"
    common = [project, f"-p:RuntimeIdentifiers={rid}", "-p:Configuration=Release", "-m:1"]
    sdk_run(dotnet, ["restore", *common, "--configfile", config, "--no-http-cache", "--packages", cache],
            project, work, "restore")
    resolutions = {}
    restore = {}
    for name, path in projects.items():
        restore[name] = assets = read_json(path.parent / "obj/project.assets.json")
        direct, source = graph[name]
        check_restore_origin(assets, path, cache, config, feed, version, source_projects=source, direct_packages=direct)
        resolutions[name] = resolve_assets(assets, cache, feed, packages, version, rid, source_projects=projects,
                                           required_packages=REQUIRED_PACKAGES if name == RENDER else direct)
    write_json(work / "evidence/restore.json", resolutions)
    sdk_run(dotnet, ["build", *common, "--no-restore"], project, work, "build")
    write_json(work / "evidence/compile-references.json", {
        name: check_compile_references(path, restore[name], resolutions[name]) for name, path in projects.items()
    })
    output = project.parent / "bin/Release/net10.0"
    native = contained_file(output, f"runtimes/{rid}/native/{LIBRARIES[rid]}")
    asset = resolutions[RENDER][f"{NATIVE}/{version}"][native.relative_to(output).as_posix()]
    check_hash(native, digest, "NATIVE_HASH")
    require(asset["publish"] and asset["sha256"] == digest, "NATIVE_HASH", path=str(native))
    assemblies = package_assemblies(resolutions[RENDER], output)
    for name in projects:
        path = contained_file(output, f"{name}.dll")
        require(name not in assemblies and name.casefold() not in packages, "PROJECT_REFERENCE", project=name)
        assemblies[name] = {"Path": str(path), "Sha256": sha256(path), "Cache": None}

    proof = {"Assemblies": assemblies, "Native": {"Path": str(native), "Sha256": digest, "Abi": manifest["abi"],
                                                  "Rid": rid}, "Project": str(project)}
    write_json(work / "evidence/expected.json", proof)
    return proof
