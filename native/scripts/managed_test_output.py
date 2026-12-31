"""Find and stage the Release output of a native managed test project."""

import subprocess
import xml.etree.ElementTree as ET

from native_source import source_identity
from native_stage import LIBRARIES, domain_set, sha256, validate

MAC_RID = "osx-arm64"


def test_assembly(project, *, required=True):
    name = ET.parse(project).findtext(".//AssemblyName") or project.stem
    assembly = project.parent / "bin/Release/net10.0" / f"{name}.dll"
    if required and not assembly.is_file():
        raise ValueError(f"Missing Release test output for {project}")
    return assembly


def current_library_digest(library, domains):
    stage = library.parents[1]
    if library != stage / "lib" / MAC_RID:
        raise ValueError(f"Expected the downloaded {MAC_RID} stage, got {library}")
    entries = validate(stage, domain_set(domains), {MAC_RID}, source_identity(), require_current_commit=True)
    return entries[MAC_RID]["library"]["sha256"]


def check_library_copies(output, digest):
    native = LIBRARIES[MAC_RID]
    for path in (output / native, output / "runtimes" / MAC_RID / "native" / native):
        if not path.is_file() or path.is_symlink() or sha256(path) != digest:
            raise ValueError(f"Test output library does not match the current {MAC_RID} stage: {path}")


def stage_test_output(project, assembly, properties, job, digest, *, root, environment):
    subprocess.run(
        ["dotnet", "msbuild", project, "-target:StageNativeAssets", "-property:Configuration=Release",
         f"-property:RuntimeIdentifier={MAC_RID}", f"-property:TargetDir={assembly.parent}/", *properties,
         *(["-property:KhaozNativeLibraryOnly=true"] if job == "physics" else [])],
        check=True, cwd=root, env=environment,
    )
    check_library_copies(assembly.parent, digest)
