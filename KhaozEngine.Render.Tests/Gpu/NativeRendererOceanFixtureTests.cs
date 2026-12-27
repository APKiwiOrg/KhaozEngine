using System;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererOceanFixtureTests(ITestOutputHelper output)
{
    // The other tests of these fixtures run the managed producer alone or read managed bindings.
    [NativeRendererCandidateTheory]
    [InlineData("focus without strength")]
    [InlineData("warp without amplitude")]
    [InlineData("sectors without focus")]
    [InlineData("onshore focus")]
    [InlineData("sector counts")]
    [InlineData("partial focus")]
    [InlineData("rotated cascades")]
    [InlineData("domain warp")]
    [InlineData("focus, rotation and warp")]
    [InlineData("aged and fresh scene")]
    [InlineData("shoaling and surf")]
    [InlineData("surf under whitecaps")]
    [InlineData("travelling surf")]
    [InlineData("swapped bathymetry")]
    [InlineData("beach without bathymetry")]
    [InlineData("beach")]
    [InlineData("beach without surf")]
    [InlineData("beach without shoaling")]
    [InlineData("later beach")]
    [InlineData("eye height")]
    [InlineData("elevated eye")]
    [InlineData("tight glint")]
    [InlineData("distant whitecaps")]
    [InlineData("both grids")]
    [InlineData("lake beside a sea")]
    [InlineData("two seas")]
    public void OceanFixturesHoldOnNative(string fixture)
    {
        bool shore = false;
        Action run = fixture switch
        {
            "focus without strength" => Focus(tests => tests.AFocusPointWithZeroStrengthIsStillTheUnfocusedSea()),
            "warp without amplitude" => Focus(tests => tests.TheWarpWavelengthAloneChangesNothingWhileTheAmplitudeIsZero()),
            "sectors without focus" => Focus(tests => tests.TheSectorCountAloneChangesNothingWhileTheFocusIsOff()),
            "onshore focus" => Focus(tests => tests.TheOnshoreFocusRotatesTheSurfaceWithoutBreakingIt()),
            "sector counts" => Focus(tests => tests.TheSectorCountChangesTheBlendWithoutChangingWhetherItIsASea()),
            "partial focus" => Focus(tests => tests.APartialFocusStillRendersASea()),
            "rotated cascades" => Focus(tests => tests.PerCascadeRotationOffsetsDecorrelateTheLatticesWithoutBreakingTheSurface()),
            "domain warp" => Focus(tests => tests.TheDomainWarpBendsTheSamplingDomainWithoutBreakingTheSurface()),
            "focus, rotation and warp" => Focus(tests => tests.AllThreeTogetherStillRenderASea()),
            "aged and fresh scene" => Focus(tests => tests.TheSameSamplingFrameRendersTheSamePictureTwice()),
            "shoaling and surf" => Shore(new WaterShoreGpuTests().ADepthFieldCalmsTheShallowsAndBreaksSurfOnThem),
            "surf under whitecaps" => Shore(new WaterShoreGpuTests().Overdriven_whitecaps_do_not_amplify_or_flatten_the_surf_gradient),
            "travelling surf" => Shore(new WaterShoreGpuTests().TheSurfBandTravelsWithTheWavesRatherThanSittingStill),
            "swapped bathymetry" => Shore(new WaterBathymetrySwapGpuTests().ReplacingTheDepthFieldOnOneSceneRendersTheNewShore),
            "beach without bathymetry" => new WaterSurfProbe().Beach_without_bathymetry,
            "beach" => Shore(new WaterSurfProbe().Beach_with_shoaling_and_surf),
            "beach without surf" => Shore(new WaterSurfProbe().Beach_with_shoaling_only),
            "beach without shoaling" => Shore(new WaterSurfProbe().Beach_with_surf_only),
            "later beach" => Shore(new WaterSurfProbe().Beach_with_surf_two_seconds_later),
            "eye height" => new WaterDistanceBandingProbe().Ocean_from_beach_eye_height,
            "elevated eye" => new WaterDistanceBandingProbe().Ocean_from_slight_elevation,
            "tight glint" => new WaterDistanceBandingProbe().Ocean_sun_glitter_with_a_tight_lobe,
            "distant whitecaps" => new WaterWhitecapCoverageGpuTests(output).DistantWhitecapsKeepThePerVertexCoverage,
            "both grids" => new WaterClipmapAcceptanceTests(output).TheClipmapDrawsTheSameSeaTheCameraFocusedGridDraws,
            "lake beside a sea" => () => new PerPlaneWaterLookGpuTests(output, new()).AnOverriddenPlaneRendersStillBesideTheSceneSeaInTheSameFrame(),
            "two seas" => () => new PerPlaneWaterLookGpuTests(output, new()).WithNoLookOnEitherPlaneTheTwoFootprintsMeasureTheSame(),
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        };
        // A packet names a bathymetry by its object, and each run makes its own.
        SkinnedFixturePreview.HoldOnNative(fixture.Replace(' ', '_').Replace(",", ""), run, output, ownFields: shore);

        Action Shore(Action test)
        {
            shore = true;
            return test;
        }

        static Action Focus(Action<OceanFocusGpuTests> test) => () =>
        {
            using var sea = new OceanFocusScene { ObservesMaps = false };
            test(new OceanFocusGpuTests(sea));
        };
    }
}
