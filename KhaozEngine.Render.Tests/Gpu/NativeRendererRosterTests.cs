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
        UnportedSceneNames.Select(name => new object[] { name });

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

    [NativeRendererCandidateTheory]
    [MemberData(nameof(UnportedScenes))]
    public void UnportedSceneRefusesBeforeAFrameIsReturned(string name)
    {
        var scene = new GoldenSnapshotTests(output);
        Action capture = typeof(GoldenSnapshotTests).GetMethod(name)!.CreateDelegate<Action>(scene);
        var renderer = Environment.GetEnvironmentVariable("KE_RENDERER");
        var bake = Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS");
        try
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", "native");
            Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", null);

            var refusal = Assert.Throws<NativeRendererException>(capture);

            Assert.Equal(NativeRendererRefusal.FeatureUnported, refusal.Reason);
            Assert.Equal(NativeRendererFeature.FrameRecording, refusal.Feature);
            Assert.Equal(GpuBackendSelector.Select(), refusal.Backend);
            Assert.NotEqual(0ul, refusal.RendererToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KE_RENDERER", renderer);
            Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", bake);
        }
    }
}
