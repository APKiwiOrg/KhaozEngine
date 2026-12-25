using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.FoliageStage;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererFoliageTests(ITestOutputHelper output)
{
    static ShadowSettings Shadows() => new()
    {
        Mode = ShadowMode.ShadowMap, ShadowMapResolution = 512, ShadowCascadeCount = 2,
        PointShadows = new PointShadowSettings { FaceResolution = 64 },
    };

    [NativeRendererCandidateTheory]
    [InlineData("bloom")]
    [InlineData("ldr")]
    [InlineData("msaa")]
    [InlineData("resolved")]
    [InlineData("occluded")]
    [InlineData("combined")]
    [InlineData("atmosphere")]
    [InlineData("origin")]
    [InlineData("orthographic")]
    [InlineData("cut")]
    public void FoliageMatchesManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const int frames = 5;
        bool resolves = row is "resolved" or "combined";
        var cut = row == "cut" ? InteriorCutStage.Field(Centre(row)) : null;
        int observed = 0;
        PairedRendererParity.Run(device, "foliage_" + row, Width, Height, scene =>
        {
            var stage = new FoliageStage(scene, row);
            scene.InteriorCut = cut;
            return stage.Draw;
        }, output, compareGolden: false, frames: frames, compareEveryFrame: true, shadows: Shadows(),
            compareBeforePixels: (managed, native, trace) =>
            {
                int frame = observed++;
                var calls = PairedFoliage.Compare(managed, native, trace);
                NativeRendererMaterialTests.CompareInstances(managed, native, trace);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());

                var stats = native.LastFoliageStats;
                Assert.Equal(frame == 0 ? MeadowBytes + ThicketBytes : 0, stats.InstanceUploadBytes);
                Assert.InRange(calls.Length, 1, stats.TestedPatches - 1);
                Assert.Equal(FoliageStage.Grounded(row) ? 2 : 0, native.CopyNativeRecordedDiagnostics(
                    (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_GROUND_DRAWS, []) / Unsafe.SizeOf<khaoz_render_ground_draw>());
                Assert.Contains(calls, call => call.opaque != 0);
                Assert.Contains(calls, call => call.opaque == 0);
                Assert.True(native.LastShadowPassDiagnostics.Rendered);
                Assert.Equal(frame > 0 ? 2 : 0, native.PointShadowedLights);
                Assert.Equal(resolves, native.TemporalActive);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row is "occluded" or "combined" ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled,
                    native.EffectiveAmbientOcclusion);
            });
        Assert.Equal(frames, observed);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("submissions")]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("later view")]
    [InlineData("released")]
    [InlineData("late motion")]
    [InlineData("resized")]
    [InlineData("first sight")]
    [InlineData("disposed")]
    [InlineData("unloaded")]
    [InlineData("handed back")]
    public void FoliageKeepsTheStateOfManagedFromFrameToFrame(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const long all = MeadowBytes + ThicketBytes;
        long[] uploads = path switch
        {
            "later view" or "released" => [0, 0, 0, 0, 0, 0],
            "first sight" => [MeadowBytes, ThicketBytes, 0, 0, 0, 0],
            "disposed" => [all, 0, 0, ThicketBytes, 0, 0],
            _ => [all, 0, 0, 0, 0, 0],
        };
        // Whether motion is on while the plants are submitted, and when the view is drawn.
        (bool Submitted, bool Drawn)[] motion = path == "late motion"
            ? [(false, false), (true, true), (false, true), (true, true), (true, false), (true, true)] : [];
        bool later = path is "later view" or "released", between = later || path is "dropped" or "refused";
        // The view before a later one has a size of its own.
        var (width, height) = later ? (132, 90) : (Width, Height);
        var repeats = new Dictionary<Scene3D, RepeatView>();
        var firstViews = new Dictionary<Scene3D, FoliageFrameStats>();
        var returned = new Dictionary<Scene3D, int>();
        int observed = 0, repeated = 0, scenes = 0;
        PairedRendererParity.Run(device, "foliage_path_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var renderer = scenes++ == 0 ? RendererKind.Managed : RendererKind.Native;
            var stage = new FoliageStage(scene, "motion");
            var camera = scene.CameraOverride!;
            if (path == "handed back") scene.RenderOrigin = new Vector3(4f, 0f, 0f);
            return frame =>
            {
                Move(motion.Length == 0 || motion[frame].Submitted);
                if (between)
                {
                    scene.Begin();
                    if (path == "refused") RefusedNativeView.Request(scene);
                    if (path == "released" && frame == 3) stage.PlantAgain();
                    stage.Draw(2 * frame);
                    scene.PrepareFrame(width, height);
                    if (path == "refused") RefusedNativeView.Refuse(device, scene, renderer, width, height);
                    if (later)
                    {
                        bool leaves = path == "released" && frame == 2;
                        if (leaves) stage.Clear();
                        var view = RecordRepeat(device, scene, width, height);
                        // Native wrote its packet while the plants still stood, and managed writes one as it draws.
                        repeats[scene] = leaves ? view with { Digest = 0 } : view;
                        firstViews[scene] = scene.LastFoliageStats;
                        stage.Aim(2 * frame + 1, yaw: 1f);
                        return;
                    }
                    scene.Begin();
                }
                Submit(2 * frame + 1);
                Move(motion.Length == 0 || motion[frame].Drawn);

                void Submit(int step)
                {
                    if (path == "submissions" && frame is 2 or 3 or 4)
                    {
                        stage.Scenery(step);
                        if (frame == 4) return;
                        if (frame == 3)
                        {
                            stage.Gusts(step);
                            stage.Breeze(step);
                        }
                        stage.Thicket(step);
                        return;
                    }
                    if (path == "disposed" && frame == 3) stage.PlantTheThicketAgain();
                    stage.Draw(step);
                    switch (path)
                    {
                        case "resized":
                            scene.Post.RenderScale = RenderScale.FixedInternal;
                            (scene.Post.RenderWidth, scene.Post.RenderHeight) = frame is 2 or 3 ? (132, 90) : (Width, Height);
                            break;
                        case "first sight":
                            scene.FrustumCulling = frame != 2;
                            if (frame is 0 or 2) stage.Aim(step, MathF.PI);
                            break;
                        case "disposed" when frame == 2:
                            stage.FellTheThicket();
                            break;
                        case "unloaded" when frame == 2:
                            scene.UnloadMesh(stage.Card);
                            break;
                        case "handed back":
                            bool culling = scene.FrustumCulling = frame % 2 == 0;
                            // Only a camera that arrives after Begin gets an origin back that it did not have.
                            scene.CameraOverride = new HandedBackCamera(camera)
                            {
                                HandedBack = () =>
                                {
                                    returned[scene] = frame + 1;
                                    scene.FrustumCulling = !culling;
                                },
                            };
                            break;
                    }
                }

                void Move(bool on) => scene.DebugView = on ? SceneDebugView.MotionVectors : SceneDebugView.None;
            };
        }, output, compareGolden: false, frames: uploads.Length, compareEveryFrame: true, repeatRender: _ => between,
            shadows: Shadows(), compareBeforePixels: (managed, native, trace) =>
            {
                if (CompareRepeats(device, $"foliage_first_view_{observed}", repeats, managed, native, width, height, output))
                {
                    Assert.Equal(firstViews[managed], firstViews[native]);
                    Assert.Equal(observed == 0 || path == "released" && observed == 3 ? all : 0, firstViews[native].InstanceUploadBytes);
                    repeated++;
                }
                if (path == "handed back") Assert.Equal(observed + 1, returned[native]);
                PairedFoliage.Compare(managed, native, trace);
                Assert.Equal(motion.Length == 0 || motion[observed].Drawn, native.TemporalActive);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());
                Assert.Equal(uploads[observed++], native.LastFoliageStats.InstanceUploadBytes);
            });
        Assert.Equal((uploads.Length, later ? uploads.Length : 0), (observed, repeated));
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void FoliageThatComesPreparedStillRefusesTheFrame(bool casts)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Width, Height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        var plate = scene.LoadMesh(FoliageAndGroundMotionGpuTests.Plate());
        scene.Begin();
        var anchor = new RenderAnchor(1, 0, 2);
        var prepared = NativeResourceUploadGpuTests.Publish(scene, device, new(null, null, new SceneFoliageSource(anchor,
            new[] { Matrix4x4.Identity }, new[] { .1f }, new[] { 0 },
            new SceneFoliageModelBinding[] { new("plate", new[] { plate }, FoliageMotionProfile.Blade, casts) },
            SceneFoliageTransformSpace.AnchorLocal), default));
        // The casting one crosses in the table of the casters alone.
        Assert.Equal(1, scene.DrawPreparedFoliage(prepared, Vector3.Zero, new FoliageRenderSettings(), anchor, [], colour: !casts, shadows: casts));
        scene.PrepareFrame(Width, Height);
        Refuse(device, scene, Width, Height, NativeRendererFeature.Foliage);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("repeated frames")]
    [InlineData("still against rigid")]
    [InlineData("wind")]
    [InlineData("interactor")]
    [InlineData("separate submissions")]
    [InlineData("origin change")]
    [InlineData("height fade")]
    [InlineData("offset root")]
    [InlineData("late camera")]
    [InlineData("late zoom")]
    [InlineData("aged scene")]
    [InlineData("wind on small blades")]
    [InlineData("bend on small blades")]
    [InlineData("empty culled and disposed")]
    [InlineData("calm profile")]
    [InlineData("shiver")]
    [InlineData("capped shrub")]
    [InlineData("aged profiles")]
    [InlineData("wind motion")]
    [InlineData("interactor motion")]
    [InlineData("zoom motion")]
    [InlineData("shiver motion")]
    [InlineData("crowded lamps")]
    public void FoliageFixturesHoldOnNative(string fixture) =>
        SkinnedFixturePreview.HoldOnNative("foliage_" + fixture.Replace(' ', '_'), fixture switch
        {
            "repeated frames" => Colour(tests => tests.RepeatedFramesKeepInstanceDataOnTheGpu()),
            "still against rigid" => Colour(tests => tests.StillFoliageMatchesTheExistingLitMesh()),
            "wind" => Colour(tests => tests.WindChangesTipsWithoutMovingTheRootsOrUploadingTransforms()),
            "interactor" => Colour(tests => tests.NearbyInteractorBendsGrassAndAnotherFloorDoesNot()),
            "separate submissions" => Colour(tests => tests.SeparateSubmissionsKeepTheirOwnWindAndFadeParameters()),
            "origin change" => Colour(tests => tests.OriginChangeDoesNotRebuildPersistentInstances()),
            "height fade" => Colour(tests => tests.ExactShaderHeightFadeMatchesAHalfHeightRigidBlade()),
            "offset root" => Colour(tests => tests.HeightFadeKeepsAnOffsetMeshRootPlanted()),
            "late camera" => Colour(tests => tests.CameraChangesAfterSubmissionUseTheRenderedFrustum()),
            "late zoom" => Colour(tests => tests.ZoomChangesAfterSubmissionUseTheRenderedPixelScale()),
            "aged scene" => Colour(tests => tests.ReusedSceneMatchesAFreshSceneAfterWindAndOriginChanges()),
            "wind on small blades" => Colour(tests => tests.WindStopsOnBladesThatAreOnlyAFewPixelsTall()),
            "bend on small blades" => Colour(tests => tests.WindFadeLeavesInteractorBendingOnAFarBlade()),
            "empty culled and disposed" => Colour(tests => tests.EmptyCulledAndDisposedBatchesDoNotDraw()),
            "calm profile" => Profile(tests => tests.ZeroAgitationCapturesAreEqualAcrossTimes()),
            "shiver" => Profile(tests => tests.ShiverChangesUpperPixelsAndLeavesRootPixelsFixed()),
            "capped shrub" => Profile(tests => tests.CappedShrubMatchesItsDisplacedRigidReference()),
            "aged profiles" => Profile(tests => tests.AgedProfileFixtureMatchesFresh()),
            "wind motion" => new FoliageAndGroundMotionGpuTests().WindReportsTheBladesOwnMotion,
            "interactor motion" => new FoliageAndGroundMotionGpuTests().AMovingInteractorReportsTheBendItCauses,
            "zoom motion" => new FoliageAndGroundMotionGpuTests().AZoomReportsTheWindFadeAtEachFramesOwnPixelScale,
            "shiver motion" => new FoliageShiverMotionGpuTests().ShiveringShrubMotionMatchesCurrentAndPreviousOracle,
            "crowded lamps" => ManyLights,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);

    static void ManyLights()
    {
        using var scene = new ManyPointLightsScene();
        var tests = new ManyPointLightsGpuTests(scene);
        tests.Every_other_receiver_keeps_its_only_contributing_light_when_it_is_queued_last(ManyPointLightsScene.Surface.Foliage);
        tests.Perspective_clusters_preserve_receivers_during_orbit_and_near_plane_motion(ManyPointLightsScene.Surface.Foliage);
    }

    static Action Colour(Action<FoliageGpuTests> run) => () =>
    {
        using var scene = new FoliageGpuScene();
        run(new FoliageGpuTests(scene));
    };

    static Action Profile(Action<FoliageProfileGpuTests> run) => () =>
    {
        using var scene = new FoliageGpuScene();
        run(new FoliageProfileGpuTests(scene));
    };
}
