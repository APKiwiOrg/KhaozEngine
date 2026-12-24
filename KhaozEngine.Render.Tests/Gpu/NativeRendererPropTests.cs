using System;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererPropTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("bloom")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("resolved")]
    [InlineData("origin")]
    [InlineData("combined")]
    public void PropsMatchManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool resolves = row is "resolved" or "combined";
        int observed = 0;
        PairedRendererParity.Run(device, "props_" + row, 208, 128, scene => new PropStage(scene, row).Draw, output,
            compareGolden: false, frames: PropStage.Frames, compareEveryFrame: true, compareCascadeUploads: true,
            shadows: new ShadowSettings
            {
                Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
                PointShadows = new PointShadowSettings { FaceResolution = 64 },
            }, compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                Assert.Equal(PropStage.PartCount, PairedHighlights.CompareHulls(managed, native, trace));
                Assert.Equal((2 * PropStage.PartCount, 2), PairedHighlights.CompareOutlines(device, managed, native, trace));
                PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: frame > 0);
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());

                Assert.Equal(PropStage.Instances, native.DrawnInstances);
                Assert.Equal(frame > 0 ? 2 : 0, native.PointShadowedLights);
                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                Assert.Equal(resolves, native.TemporalActive);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row == "combined" ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled, native.EffectiveAmbientOcclusion);
            });
        Assert.Equal(PropStage.Frames, observed);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("glowing panel")]
    [InlineData("glow that blooms")]
    [InlineData("welded facets")]
    public void PropFixturesHoldOnNative(string fixture) =>
        SkinnedFixturePreview.HoldOnNative("prop_" + fixture.Replace(' ', '_'), fixture switch
        {
            "glowing panel" => new MaterialEmissiveGoldenTests(output).Golden3D_GltfEmissive,
            "glow that blooms" => new MaterialEmissiveGoldenTests(output).Emissive_FeedsBloomUnderHdr_Golden,
            "welded facets" => new SilhouetteContinuityGoldenTests()
                .Golden3D_Silhouette_WeldedFacetsStayContinuousAndSceneDepthOccludesThem,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);
}
