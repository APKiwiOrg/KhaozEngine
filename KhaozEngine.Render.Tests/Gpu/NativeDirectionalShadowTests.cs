using System;
using System.Numerics;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal delegate byte[] ShadowFixtureCapture(string name, int width, int height, Action<Scene3D> setup,
    Action<Scene3D> drawFrame, int frames);

internal static class ShadowFixtureSnapshots
{
    internal static byte[] Capture(string name, int width, int height, Action<Scene3D> setup,
        Action<Scene3D> drawFrame, int frames) => Render3DSnapshot.Capture(width, height, setup, drawFrame, frames);
}

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeDirectionalShadowTests(ITestOutputHelper output)
{
    internal const string ShadowMapFixture = nameof(GoldenSnapshotTests.Golden3D_ShadowMap);

    [NativeRendererCandidateTheory]
    [InlineData(ShadowMapFixture)]
    [InlineData(nameof(CascadeShadowGpuTests.Golden3D_CascadeWide))]
    [InlineData(nameof(CascadeShadowGpuTests.Golden3D_CascadeHandoff))]
    [InlineData(nameof(LowSunShadowGoldenTests.Golden3D_LowSunTallCaster_ShadowsTheGround))]
    [InlineData(nameof(ShadowContactGoldenTests.Golden3D_ShadowMap_ContactConnectsAtFeet_NoAcne))]
    public void DirectionalShadowsMatchManagedPixelsAndWorkload(string fixture)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        switch (fixture)
        {
            case ShadowMapFixture:
                var golden = new GoldenSnapshotTests(output)
                {
                    VerifyCapture = (width, height, setup, draw, frames, settings) =>
                    {
                        Compare("scene3d_shadow_map", width, height, setup, draw, frames, settings);
                        throw new NativeGoldenCapture.Verified();
                    },
                };
                Assert.Throws<NativeGoldenCapture.Verified>(golden.Golden3D_ShadowMap);
                break;
            case nameof(CascadeShadowGpuTests.Golden3D_CascadeWide):
                new CascadeShadowGpuTests { Capture = Capture }.Golden3D_CascadeWide();
                break;
            case nameof(CascadeShadowGpuTests.Golden3D_CascadeHandoff):
                new CascadeShadowGpuTests { Capture = Capture }.Golden3D_CascadeHandoff();
                break;
            case nameof(LowSunShadowGoldenTests.Golden3D_LowSunTallCaster_ShadowsTheGround):
                new LowSunShadowGoldenTests { Capture = Capture }.Golden3D_LowSunTallCaster_ShadowsTheGround();
                break;
            case nameof(ShadowContactGoldenTests.Golden3D_ShadowMap_ContactConnectsAtFeet_NoAcne):
                new ShadowContactGoldenTests { Capture = Capture }.Golden3D_ShadowMap_ContactConnectsAtFeet_NoAcne();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fixture));
        }

        if (device is CppGpuDevice checkedVulkan) Assert.Equal(0u, checkedVulkan.ValidationState.Errors);

        byte[] Capture(string name, int width, int height, Action<Scene3D> setup, Action<Scene3D> drawFrame, int frames) =>
            Compare(name, width, height, setup, (scene, _) => drawFrame(scene), frames, null);

        byte[] Compare(string name, int width, int height, Action<Scene3D> setup, Action<Scene3D, int> draw,
            int frames, ShadowSettings? settings)
        {
            byte[]? pixels = null;
            PairedRendererParity.Run(device, name, width, height, scene =>
            {
                setup(scene);
                return frame => draw(scene, frame);
            }, output, compareGolden: false, frames: frames, shadows: settings,
                captureComparison: capture => pixels = capture, compareCascadeUploads: fixture == ShadowMapFixture);
            return Assert.IsType<byte[]>(pixels);
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData(512, 2)]
    public void FixedCaptureReusesTheAtlasUntilTheBoundaryLayoutChanges(int resolution, int cascades)
    {
        const int width = 128, height = 96;
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        var center = new Vector3(100_000f, 0f, 100_000f);
        var size = new Vector3(7f, 4f, 7f);
        var light = new Vector3(-0.55f, -0.8f, -0.25f);
        var initial = new ShadowSettings { Mode = ShadowMode.ShadowMap };
        var camera = new IsoCamera3D { AspectRatio = (float)width / height };
        camera.Frame(center, size);
        var domain = ShadowCaptureDomain.Compute(camera.ViewProjection, -light, initial, maxCasterDistance: 20f);
        var expected = new[] { (Skipped: false, Count: initial.ResolvedCascadeCount),
            (Skipped: true, Count: initial.ResolvedCascadeCount), (Skipped: false, Count: cascades) };
        int recorded = 0;
        PairedRendererParity.Run(device, "fixed_shadow_capture", width, height, scene =>
        {
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.LightDirection = light;
            scene.SetCaptureShadowDomain(domain);
            scene.RenderOrigin = center;
            scene.Camera.Frame(center, size);
            var floor = scene.LoadMesh(MeshPrimitives.Tile(12f, 0.1f));
            var near = scene.LoadMesh(MeshPrimitives.Box());
            var outside = scene.LoadMesh(MeshPrimitives.Box());
            return frame =>
            {
                if (frame == 1)
                {
                    scene.Camera.Frame(center + Vector3.UnitX, size);
                    scene.RequestShadowMapLayout(resolution, cascades);
                }
                scene.Draw(floor, Matrix4x4.CreateTranslation(center));
                scene.Draw(near, Matrix4x4.CreateTranslation(center + new Vector3(0f, 0.5f, 0f)));
                scene.DrawShadowOnly(outside, Matrix4x4.CreateTranslation(center + new Vector3(-80f, 120f, -40f)));
            };
        }, output, compareGolden: false, frames: expected.Length, shadows: initial,
            verifyNativeDraws: (scene, _) =>
            {
                var stats = scene.LastShadowPassDiagnostics;
                Assert.Equal(expected[recorded++], (stats.Skipped, stats.CascadeCount));
            });
        Assert.Equal(expected.Length, recorded);
        if (device is CppGpuDevice checkedVulkan) Assert.Equal(0u, checkedVulkan.ValidationState.Errors);
    }
}
