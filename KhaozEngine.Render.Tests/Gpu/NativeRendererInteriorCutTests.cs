using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.TileWorld;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.InteriorCutStage;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererInteriorCutTests(ITestOutputHelper output)
{
    static ShadowSettings Shadows() => new()
    {
        Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
        PointShadows = new PointShadowSettings { FaceResolution = 128 },
    };

    [NativeRendererCandidateTheory]
    [InlineData("bloom")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("resolved")]
    [InlineData("origin")]
    [InlineData("orthographic")]
    public void ACutMatchesManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var at = Centre(row);
        InteriorHeightField house = Field(at), moved = Field(at, .5f);
        // Relevance is tested per block of cells, and the moved field has none near the outlined prop beside the house.
        (InteriorHeightField? Field, (int Hulls, int OutlineParts) Cut)[] steps =
            [(house, (2, 4)), (house, (2, 4)), (moved, (2, 3)), (null, default), (moved, (2, 3)), (moved, (2, 3))];
        int observed = 0;
        PairedRendererParity.Run(device, "interior_cut_" + row, Width, Height, scene =>
        {
            var stage = new InteriorCutStage(scene, row);
            return frame =>
            {
                scene.InteriorCut = steps[frame].Field;
                stage.Draw(frame);
            };
        }, output, compareGolden: false, frames: steps.Length, compareEveryFrame: true, shadows: Shadows(),
            compareBeforePixels: (managed, native, trace) =>
            {
                var step = steps[observed++];
                Assert.Equal(step.Cut, PairedInteriorCut.Compare(device, managed, native, trace, step.Field));
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());
                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                Assert.Equal(observed > 1 ? 2 : 0, native.PointShadowedLights);
                Assert.Equal(row == "resolved", native.TemporalActive);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
            });
        Assert.Equal(steps.Length, observed);
        CheckValidation(device);
    }

    // Nothing but the cut changes, so only a cut that a kept shadow does not hold can draw the shadows again.
    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("later view")]
    [InlineData("handed back")]
    [InlineData("direction read")]
    public void AViewDrawsTheCutItAsksForPastAnotherOne(string between)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        InteriorHeightField house = Field(default), moved = Field(default, .5f), wide = Field(default, -.25f, 40),
            far = Field(default, 1f);
        (InteriorHeightField? Field, InteriorHeightField? Between, bool Rebased)[] steps =
        [
            (house, null, false), (house, far, false), (moved, null, false), (wide, far, false), (null, house, false),
            (wide, null, false), (wide, null, true), (house, far, true), (moved, moved, true), (wide, house, true),
        ];
        // The camera sets the other cut when managed asks it again while drawing, or with another look when native returns its origin.
        bool later = between == "later view", handedBack = between == "handed back", byCamera = handedBack || between == "direction read";
        ColorGradeLut look = NativeGradeFaultTests.SolidLook(new(.9f, .3f, .1f)),
            otherLook = NativeGradeFaultTests.SolidLook(new(.1f, .3f, .9f));
        var changes = new Dictionary<Scene3D, int>();
        var repeats = new Dictionary<Scene3D, RepeatView>();
        int observed = 0, repeated = 0;
        PairedRendererParity.Run(device, "interior_cut_path_" + between.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = new InteriorCutStage(scene, handedBack ? "bloom" : "ldr");
            var camera = scene.CameraOverride!;
            if (handedBack)
            {
                scene.RenderOrigin = new Vector3(4f, 0f, 0f);
                scene.Post.ColorGrade.Strength = .5f;
            }
            return index =>
            {
                var step = steps[index];
                if (step.Rebased) scene.RenderOrigin = new Vector3(8f, 0f, -8f);
                if (byCamera)
                {
                    scene.Post.ColorGrade.Look = look;
                    void Change()
                    {
                        changes[scene] = index + 1;
                        scene.InteriorCut = step.Between;
                        if (handedBack) scene.Post.ColorGrade.Look = otherLook;
                    }
                    int reads = 0;
                    void ChangeAfterTheFirstRead()
                    {
                        if (++reads > 1) Change();
                    }
                    // Only a camera that arrives after Begin gets an origin back that it did not have.
                    scene.CameraOverride = new HandedBackCamera(camera)
                    {
                        HandedBack = handedBack ? Change : null, DirectionRead = handedBack ? null : ChangeAfterTheFirstRead,
                    };
                }
                else if (index > 0)
                {
                    var renderer = scene.LastFrameRenderer;
                    scene.Begin();
                    scene.InteriorCut = step.Between;
                    if (between == "refused") RefusedNativeView.Request(scene);
                    stage.Draw(0);
                    scene.PrepareFrame(Width, Height);
                    if (between == "refused") RefusedNativeView.Refuse(device, scene, renderer, Width, Height);
                    if (later) repeats[scene] = RecordRepeat(device, scene, Width, Height);
                    else scene.Begin();
                }
                scene.InteriorCut = step.Field;
                if (!later || index == 0) stage.Draw(0);
            };
        }, output, compareGolden: false, frames: steps.Length, compareEveryFrame: true,
            repeatRender: index => index > 0 && !byCamera, shadows: Shadows(), compareBeforePixels: (managed, native, trace) =>
            {
                if (CompareRepeats(device, $"interior_cut_first_view_{observed}", repeats, managed, native, Width, Height, output))
                    repeated++;
                if (handedBack) Assert.Equal(observed + 1, changes[native]);
                else if (byCamera)
                {
                    Assert.False(changes.ContainsKey(native), "Native asked the camera of a view twice.");
                    Assert.Equal(observed + 1, changes[managed]);
                    // The lamps cast from the second frame on.
                    Assert.Equal(observed > 0, managed.LastShadowPassDiagnostics.PointFaceDrawCalls > 0);
                }
                PairedInteriorCut.Compare(device, managed, native, trace, steps[observed++].Field);
            });
        Assert.Equal((steps.Length, later ? steps.Length - 1 : 0), (observed, repeated));
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("colour")]
    [InlineData("colour and motion")]
    [InlineData("no opt in")]
    [InlineData("opted in miss")]
    [InlineData("reused scene")]
    [InlineData("rebased boundary")]
    [InlineData("cascade")]
    [InlineData("point")]
    [InlineData("cascade opt out")]
    [InlineData("point opt out")]
    [InlineData("reused shadows")]
    [InlineData("outline coverage")]
    [InlineData("extruded hull")]
    [InlineData("highlight opt out")]
    [InlineData("reused highlights")]
    [InlineData("hull below the top")]
    [InlineData("cell boundaries")]
    [InlineData("height boundaries")]
    [InlineData("tile world")]
    public void InteriorFixturesHoldOnNative(string fixture)
    {
        // Those build a field on each run, so its key differs between the two renderers.
        bool ownFields = fixture is "hull below the top" or "cell boundaries" or "height boundaries" or "tile world";
        SkinnedFixturePreview.HoldOnNative("interior_" + fixture.Replace(' ', '_'), fixture switch
        {
            "colour" => Colour(tests => tests.ColourCutsOnlyInteriorPixels()),
            "colour and motion" => Colour(tests => tests.ColourAndMotionCutTogether()),
            "no opt in" => Colour(tests => tests.NoOptInIsByteIdentical()),
            "opted in miss" => Colour(tests => tests.OptedInMissIsByteIdentical()),
            "reused scene" => Colour(tests => tests.ReusedSceneMatchesFreshSceneAfterFieldAndModeChanges()),
            "rebased boundary" => Colour(tests => tests.RebasedBoundaryMatchesCpu()),
            "cascade" => Shadow(tests => tests.CascadeCutsTheOutsideHalf()),
            "point" => Shadow(tests => tests.PointCutsTheOutsideHalf()),
            "cascade opt out" => Shadow(tests => tests.CascadeOptOutIsByteIdentical()),
            "point opt out" => Shadow(tests => tests.PointOptOutIsByteIdentical()),
            "reused shadows" => Shadow(tests => tests.ReusedShadowSceneMatchesFreshAfterChangingFieldsAndPasses()),
            "outline coverage" => Highlight(tests => tests.BothOutlineCoverageTargetsCut()),
            "extruded hull" => Highlight(tests => tests.SilhouetteCutsTheExtrudedHull()),
            "highlight opt out" => Highlight(tests => tests.HighlightOptOutIsByteIdentical()),
            "reused highlights" => Highlight(tests => tests.ReusedSceneMatchesFreshAfterHighlightAndFieldChanges()),
            "hull below the top" => Highlight(tests => tests.SilhouetteCutsHullBelowInteriorTopWhenTheModelBoundsMiss()),
            "cell boundaries" => Highlight(tests => tests.RepresentedCellBoundariesMatchCpuInColourOutlineAndSilhouette()),
            "height boundaries" => Highlight(tests =>
                tests.RepresentedHeightBoundariesMatchCpuAwayFromOriginInEveryHighlightPath()),
            "tile world" => TileWorld,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output, ownFields: ownFields);

        static void TileWorld()
        {
            var tests = new TileWorldInteriorCutCaptureGpuTests();
            tests.SnapshotCutsIndoorPropAndPreservesOutdoorPixelsOnTheFirstFrame();
            tests.UnsetOptionsPreserveExistingSnapshotBytes();
        }

        static Action Colour(Action<InteriorCutGpuTests> run) => () =>
        {
            using var stage = new InteriorCutGpuTests.Stage();
            run(new InteriorCutGpuTests(stage));
        };

        static Action Shadow(Action<InteriorCutShadowGpuTests> run) => () =>
        {
            using var stage = new InteriorCutShadowGpuTests.Stage();
            run(new InteriorCutShadowGpuTests(stage));
        };

        static Action Highlight(Action<InteriorCutHighlightGpuTests> run) => () =>
        {
            using var stage = new InteriorCutHighlightGpuTests.Stage();
            run(new InteriorCutHighlightGpuTests(stage));
        };
    }
}
