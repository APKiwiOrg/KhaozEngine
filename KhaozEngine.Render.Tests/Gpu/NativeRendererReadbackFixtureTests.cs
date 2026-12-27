using System;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Runs the fixtures that read the shadow atlas, the temporal counts or the kept uploads on native.</summary>
[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererReadbackFixtureTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData("cascade store intent")]
    [InlineData("frustum culled caster")]
    [InlineData("hlod crossfade shadows")]
    [InlineData("prop crossfade shadows")]
    [InlineData("early culled casters")]
    [InlineData("compacted refit")]
    [InlineData("temporal counts")]
    [InlineData("cut shimmer")]
    [InlineData("cascade cut")]
    public void ReadbackFixturesHoldOnNative(string fixture)
    {
        const string variable = "KE_RENDERER";
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "native");
        try
        {
            switch (fixture)
            {
                case "cascade store intent":
                    var intent = new CascadeStoreIntentGpuTests(output);
                    intent.DiscardingWorkingDepthKeepsGpuSkinsBehindRigidCastersAndInTheAtlas(0f);
                    intent.DiscardingWorkingDepthKeepsGpuSkinsBehindRigidCastersAndInTheAtlas(0.5f);
                    break;
                case "frustum culled caster":
                    new FrustumCullingGpuTests().Offscreen_caster_is_camera_culled_yet_still_writes_the_shadow_map();
                    break;
                case "hlod crossfade shadows":
                    new HlodCrossfadeShadowCoverageGpuTests(output).Crossfade_halves_cover_the_caster_between_them_across_the_band();
                    break;
                case "prop crossfade shadows":
                    new PropLodCrossfadeGpuTests(output).ComplementaryLodHalvesPreserveColorAndShadowCoverageAtTheMidpoint();
                    break;
                case "early culled casters": HoldEarlyCulling(); break;
                case "compacted refit":
                    new ShadowRerecordBenchGpuTests(output).Compacted_refit_preserves_the_atlas_from_drawing_every_caster();
                    break;
                case "temporal counts": HoldCounts(); break;
                case "cut shimmer": new TemporalDebugViewGoldenTests(output).A_cut_shows_no_shimmer_on_its_first_frame(); break;
                case "cascade cut":
                    using (var stage = new InteriorCutShadowGpuTests.Stage())
                        new InteriorCutShadowGpuTests(stage).CascadeCutsTheOutsideHalf();
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(fixture));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    static void HoldEarlyCulling()
    {
        using var scene = new RigidEarlyCullingScene();
        var culling = new RigidEarlyCullingGpuTests(scene);
        culling.OffscreenCastersSurviveCompactionWithTheirShadowMapUnchanged();
        culling.SeparateMeshOptOutEnteringAndLeavingViewKeepsTheShadowAtlas();
        culling.OptOutGapBetweenSameMeshCastersKeepsTheShadowAtlas();
    }

    void HoldCounts()
    {
        var counts = new TemporalCountProbeGpuTests(output);
        counts.ARevealedBackgroundIsCountedAsDisoccluded();
        counts.AStillFrameCountsAlmostNothing();
        counts.ASharpChangeOfColourIsCountedAsClipped();
        counts.TheDisoccludedCountIsTheResolvesOwnDecisionAtEverySample(TemporalHistoryDetail.Display);
        counts.TheDisoccludedCountIsTheResolvesOwnDecisionAtEverySample(TemporalHistoryDetail.Fine);
    }
}
