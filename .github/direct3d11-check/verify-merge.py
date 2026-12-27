from pathlib import Path
import os
import subprocess
import xml.etree.ElementTree as ET

ROOT = Path.cwd()
RESULTS = Path(os.environ["RUNNER_TEMP"]) / "results"
RESULTS.mkdir(exist_ok=True)
RENDER = "KhaozEngine.Render.Tests"
TOOLING = "tools/Renderer.Perf.Tooling.Tests"
GAME = "KhaozEngine.Game.Tests"
VERIFIER = "tools/Renderer.Perf.Verify"
BACKEND = "KhaozEngine.Gpu/GpuBackendSelector.cs"
FOLIAGE = f"{RENDER}/Gpu/FoliageNativeMutationGpuTests.cs"
STAGE = Path(os.environ["RUNNER_TEMP"]) / "native-stage/lib/linux-x64"
BUILD_ARGS = [
    "-c", "Release", "-nologo", "-p:ShouldUnsetParentConfigurationAndPlatform=false",
    f"-p:KhaozNativeLibPath={STAGE}", "-p:KhaozNativeLibraryOnly=true",
]
def filter_for(*names):
    return "|".join("FullyQualifiedName~" + name for name in names)


CHECKS = (
    (RENDER, "retirement", filter_for("BackendRetirementTests", "ProviderFallbackTests",
                                    "WindowedProviderAdoptionTests", "Direct3D11RedirectFailureTests"), 45),
    (RENDER, "foliage", filter_for("FoliageNativeMutationGpuTests", "FoliageCutPixelIdentityGpuTests"), 6),
    (RENDER, "render-contracts", filter_for("ComputeAsyncReadbackGpuTests", "FrameCommandCountShapeTests",
                                           "FrameUniformUploadShapeGpuTests", "WaterVolumeLayoutTests"), 4),
    ("KhaozEngine.Gpu.Vulkan.Tests", "vulkan", filter_for(
        "ManagedWindowPresentRoutesTheBorrowedFramebufferAndRejectsStaleRecordings",
        "ManagedWindowClosePreservesTheDeviceForContextRetry",
        "ManagedWindowDetachAllocationFailureRetainsDeviceForRetry",
        "ManagedWindowCaptureSeparatesRequestedSupportAndCurrentImage",
        "ManagedWindowCopyReportsTheRefusingRuleAndIdentifiers",
        "ManagedWindowWithoutPresentFencesWarnsOnceAndReportsItsRoute"), 6),
    ("KhaozEngine.Tests", "architecture", filter_for("ArchitectureTests"), 1),
    ("KhaozEngine.Foundation.Tests", "telemetry", filter_for("TelemetrySessionHeaderTests"), 1),
    ("KhaozEngine.MapEditor.Tests", "map-editor", filter_for("RenderServiceTests", "MapEditorSceneTests"), 1),
    (GAME, "startup", filter_for("StartupFailureMessageTests"), 1),
    ("KhaozEngine.Showcase.Tests", "showcase-telemetry", filter_for("ShowcaseTelemetryTests"), 3),
    (TOOLING, "renderer-tooling", filter_for("RendererPerfWaterOpticsWorkflowTests", "RendererPerfWaterOpticsPresetTests",
                                        "RendererPerfProtocolTests", "RendererPerfControlTimingTests",
                                        "RendererPerfProfilePublicationTests", "RendererPerfCompiler",
                                        "RendererPerfMetalDiagnosticsTests", "RendererPerfColdLifecycleTests"), 1),
)
RECEIPT = "WeeklyRowFinishesAFrameWithTheManagedRenderer"


def build(project):
    print(f"::group::Build {project}", flush=True)
    command = ["dotnet", "build", project, *BUILD_ARGS, "-v", "quiet"]
    result = subprocess.run(command, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    print(result.stdout, flush=True)
    print("::endgroup::", flush=True)
    if result.returncode:
        (RESULTS / f"{Path(project).name}-build.log").write_text(result.stdout)
        errors = [line.strip() for line in result.stdout.splitlines() if ": error " in line]
        for error in list(dict.fromkeys(errors))[:5]:
            print("::error::" + error.replace("%", "%25"), flush=True)
        result.check_returncode()


def test(name, project, selection, *, fault=None, expected_methods=(), min_pass=1, env=None):
    selection = selection if "FullyQualifiedName" in selection else "FullyQualifiedName~" + selection
    print(f"::group::{name}", flush=True)
    trx = RESULTS / f"{name}.trx"
    proc = subprocess.run([
        "dotnet", "test", project, *BUILD_ARGS, "--no-build", "--filter", selection,
        "--logger", f"trx;LogFileName={trx.name}", "--results-directory", str(RESULTS),
    ], env=env)
    rows = ET.parse(trx).getroot().findall(".//{*}UnitTestResult")
    failed = [row for row in rows if row.get("outcome") == "Failed"]
    passed = sum(row.get("outcome") == "Passed" for row in rows)
    for row in failed:
        print(row.get("testName"))
    if fault:
        assert proc.returncode == 1 and len(failed) == len(expected_methods), (name, proc.returncode, len(failed))
        assert sorted(row.get("testName", "").split("(", 1)[0].rsplit(".", 1)[-1] for row in failed) == sorted(expected_methods)
        errors = [row.findtext(".//{*}Message", "") for row in failed]
        assert all("Assert." in error or (name.startswith("redirect-to-retired-")
                   and "GpuBackendRetiredException" in error) for error in errors), (name, errors)
    else:
        assert proc.returncode == 0 and not failed and passed >= min_pass, (name, proc.returncode, passed)
    print(f"::endgroup::\n{name}: {passed} passed, {len(failed)} failed", flush=True)
    return trx


def receipt(trx, expected):
    result = subprocess.run(["python3", "-B", "scripts/ci-product-trx.py", "--require-all", str(trx), RENDER])
    assert result.returncode == expected, (trx.name, result.returncode)


def run_renderer_receipt(name, env):
    receipt(test(name, RENDER, RECEIPT, env=env), 0)



def main():
    for project, name, selection, required in CHECKS:
        if name != "foliage" and name != "render-contracts":
            build(project)
        env = dict(os.environ)
        if name == "vulkan":
            env["KE_NATIVE_TESTS"] = "1"
            env["KE_GPU_WINDOW_FIXTURE_LIBRARY"] = str(
                ROOT / os.environ["BUILD_DIR"] / "libkhaoz_gpu_window_fixture.so")
        if project == TOOLING:
            build(VERIFIER)
        test(name, project, selection, min_pass=required, env=env)
    run_renderer_receipt("managed-renderer", dict(os.environ, KE_VERIFY_MANAGED_RENDERER="1", KE_RENDERER="managed"))
    subprocess.run(["git", "diff", "--exit-code"], check=True)


if __name__ == "__main__":
    main()
