using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
public sealed class NativeRendererRosterTests(ITestOutputHelper output)
{
    static readonly string[] UnportedSceneNames =
    [
        nameof(GoldenSnapshotTests.DefaultPost_RendersUprightWithoutOutline),
        nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene),
        nameof(GoldenSnapshotTests.Golden3D_AlphaOverlap),
        nameof(GoldenSnapshotTests.Golden3D_Beam_DepthInterleaved),
        nameof(GoldenSnapshotTests.Golden3D_Bloom),
        nameof(GoldenSnapshotTests.Golden3D_Distortion),
        nameof(GoldenSnapshotTests.Golden3D_FilledOverlay),
        nameof(GoldenSnapshotTests.Golden3D_FixedAsymmetricScene),
        nameof(GoldenSnapshotTests.Golden3D_GroundDecals),
        nameof(GoldenSnapshotTests.Golden3D_HdrEmissiveBloom),
        nameof(GoldenSnapshotTests.Golden3D_HdrMsaa),
        nameof(GoldenSnapshotTests.Golden3D_HdrOff_MatchesLegacyChain),
        nameof(GoldenSnapshotTests.Golden3D_NormalRoughness),
        nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip),
        nameof(GoldenSnapshotTests.Golden3D_ParticlesFlipbook),
        nameof(GoldenSnapshotTests.Golden3D_ParticlesModern),
        nameof(GoldenSnapshotTests.Golden3D_PerspectiveOutline),
        nameof(GoldenSnapshotTests.Golden3D_ShadowBlob),
        nameof(GoldenSnapshotTests.Golden3D_ShadowMap),
        nameof(GoldenSnapshotTests.Golden3D_SkinnedNormalRoughness),
        nameof(GoldenSnapshotTests.Golden3D_Sky),
        nameof(GoldenSnapshotTests.Golden3D_SkyWorldSun),
        nameof(GoldenSnapshotTests.Golden3D_SplatShadow),
        nameof(GoldenSnapshotTests.Golden3D_TelegraphGroundVoid),
        nameof(GoldenSnapshotTests.Golden3D_TelegraphModern),
        nameof(GoldenSnapshotTests.Golden3D_TexturedBillboard_DepthInterleaved),
        nameof(GoldenSnapshotTests.Golden3D_TexturedMesh),
        nameof(GoldenSnapshotTests.Golden3D_Water),
    ];

    public static IEnumerable<object[]> UnportedScenes =>
        UnportedSceneNames.SelectMany(name => name is nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene)
            or nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip)
                ? new[] { new object[] { name, false }, new object[] { name, true } }
                : new[] { new object[] { name, false } });

    [Fact]
    public void EveryGoldenSnapshot3DSceneHasAnL0RefusalRow()
    {
        var golden3d = typeof(GoldenSnapshotTests).GetMethods()
            .Where(method => method.IsDefined(typeof(GpuFactAttribute), inherit: false)
                && !method.Name.StartsWith("Golden2D_", StringComparison.Ordinal))
            .Select(method => method.Name);
        Assert.Equal(golden3d.Order(StringComparer.Ordinal),
            UnportedSceneNames.Order(StringComparer.Ordinal));
    }

    [Trait("NativeRendererGpu", "Required")]
    [Trait("GpuCandidate", "Required")]
    [NativeRendererCandidateTheory]
    [MemberData(nameof(UnportedScenes))]
    public void UnportedSceneRefusesItsFirstRecord(string name, bool alternate)
    {
        var scene = new GoldenSnapshotTests(output) { VerifyFirstRecord = VerifyRefusal };
        Action capture = name switch
        {
            nameof(GoldenSnapshotTests.Golden_AtmosphereOffMatchesExistingScene) => () => scene.CaptureAtmosphereOffScene(alternate),
            nameof(GoldenSnapshotTests.Golden3D_OutlineToggle_DoesNotFlip) => () => scene.CaptureOutlineScene(alternate),
            _ => typeof(GoldenSnapshotTests).GetMethod(name)!.CreateDelegate<Action>(scene),
        };
        Assert.Throws<CaptureVerified>(capture);
    }

    static void VerifyRefusal(int width, int height, Action<Scene3D> setup, Action<Scene3D, int> draw,
        ShadowSettings? shadows)
    {
        using var gpu = GpuDeviceContext.CreateHeadless();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            (uint)width, (uint)height, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, shadows, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        setup(scene);
        scene.Begin();
        draw(scene, 0);
        scene.PrepareFrame(width, height);

        using (GpuRecording.Open(device, commands, nameof(VerifyRefusal)))
        {
            Assert.False(scene.TryRecordNativeFrame(commands, width, height, target, out var failure));
            Assert.Equal(0u, failure.RecordResults.recorded_pass_count);
            Assert.Equal(0u, failure.RecordResults.recorded_draw_count);
            var refusal = failure.ToException();
            Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
            Assert.Equal(NativeRendererFeature.FrameRecording, refusal.Feature);
            Assert.Equal(device.Backend, refusal.Backend);
        }
        throw new CaptureVerified();
    }

    sealed class CaptureVerified : Exception { }
}
