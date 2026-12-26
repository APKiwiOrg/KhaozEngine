using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Tests.Gpu.HighlightStage;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed partial class NativeRendererHighlightTests(ITestOutputHelper output)
{
    const int Width = 160, WideWidth = 208, Height = 112;

    // The first frames fill the four slots of a first buffer, and the third outgrows it. The group that draws last
    // moves on with every frame, so the masks of each kind are compared once.
    [NativeRendererCandidateTheory]
    [InlineData("ldr")]
    [InlineData("bloom")]
    [InlineData("msaa")]
    [InlineData("supersampled")]
    [InlineData("pixelated")]
    [InlineData("fixed")]
    [InlineData("motion")]
    [InlineData("resolved")]
    [InlineData("upscaled")]
    [InlineData("origin")]
    [InlineData("later view")]
    [InlineData("debug view")]
    [InlineData("combined")]
    public void HighlightsMatchManagedOnEveryOutput(string row)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool later = row == "later view", shaded = row is "bloom" or "combined", repeatCompared = false;
        string name = "highlights_" + row.Replace(' ', '_');
        var repeats = new Dictionary<Scene3D, RepeatView>();
        int observed = 0;
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var stage = new HighlightStage(scene, row);
            return frame =>
            {
                if (later && frame == 1)
                {
                    // More rows than the first view held, so the repeat grows every buffer inside one Begin.
                    stage.DrawHighlights(frame, FewHulls, FewGroups);
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                stage.Draw(frame, frame < 2 ? FewHulls : ManyHulls, frame < 2 ? FewGroups : ManyGroups);
            };
        }, output, compareGolden: false, frames: 8, compareEveryFrame: true, repeatRender: frame => later && frame == 1,
            shadows: new ShadowSettings { Mode = shaded ? ShadowMode.ShadowMap : ShadowMode.Off, ShadowMapResolution = 512, ShadowCascadeCount = 2 },
            compareBeforePixels: (managed, native, trace) =>
            {
                repeatCompared |= CompareRepeats(device, name + "_repeat", repeats, managed, native, WideWidth, Height, output);
                bool few = observed++ < 2;
                Assert.Equal(few ? FewHulls : ManyHulls, PairedHighlights.CompareHulls(managed, native, trace));
                Assert.Equal(DrawnBy(few ? FewGroups : ManyGroups), PairedHighlights.CompareOutlines(device, managed, native, trace));
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(shaded ? AmbientOcclusionStatus.Active : AmbientOcclusionStatus.Disabled, native.EffectiveAmbientOcclusion);
                Assert.Equal(row is "motion" or "resolved" or "upscaled" or "debug view" or "combined", native.TemporalActive);
                if (native.TemporalActive)
                    PairedSkinMotion.RequireSameBits(managed.ReadMotionTargetForTests(), native.ReadNativeMotionTarget());
            });
        Assert.Equal(later, repeatCompared);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData(1)]
    [InlineData(4)]
    public void AGroupWhoseMeshIsGoneLeavesTheMasksOfTheGroupBefore(int samples)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        scene.Post.Quality.AntiAliasing = samples == 1 ? AntiAliasing.Off : AntiAliasing.Msaa(samples);
        var kept = scene.LoadMesh(MeshPrimitives.Box());

        var alone = Masks(besideAGoneMesh: false);
        Assert.Equal(samples, scene.RenderTargetSampleCount);
        Assert.All(alone, mask => Assert.Contains(mask, value => value != 0));
        Assert.Equal(alone, Masks(besideAGoneMesh: true));
        CheckValidation(device);

        byte[][] Masks(bool besideAGoneMesh)
        {
            var gone = scene.LoadMesh(MeshPrimitives.Box());
            var world = Matrix4x4.CreateTranslation(scene.Camera.Target);
            scene.Begin();
            scene.Draw(kept, world);
            scene.DrawMeshOutline(kept, world, Color.White, 2f);
            if (besideAGoneMesh) scene.DrawMeshOutline(gone, world, Color.Black, 2f);
            scene.PrepareFrame(Width, Height);
            scene.UnloadMesh(gone);
            using var commands = device.Factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(NativeRendererHighlightTests)))
                scene.RenderInternal(commands, Width, Height, target);
            device.Submit(commands);
            return [PairedHighlights.Mask(scene, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE),
                PairedHighlights.Mask(scene, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE),
                PairedHighlights.Mask(scene, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_VISIBLE_DEPTH)];
        }
    }

    [NativeRendererCandidateTheory]
    [InlineData("none for a frame")]
    [InlineData("mesh unloaded")]
    [InlineData("every mesh unloaded")]
    [InlineData("dropped")]
    [InlineData("refused")]
    [InlineData("skinned part")]
    [InlineData("resized")]
    [InlineData("samples changed")]
    public void AFrameDrawsTheHighlightsManagedDraws(string path)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int refused = 0;
        var unloaded = new List<int>();
        PairedRendererParity.Run(device, "highlight_paths_" + path.Replace(' ', '_'), Width, Height, scene =>
        {
            var stage = new HighlightStage(scene, "ldr");
            return frame =>
            {
                bool between = frame == 1;
                unloaded.Clear();
                if (between && path is "dropped" or "refused")
                {
                    stage.Draw(frame + 5, ManyHulls, ManyGroups);
                    if (path == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                    scene.PrepareFrame(Width, Height);
                    if (path == "refused" && scene.LastFrameRenderer == RendererKind.Native)
                    {
                        RefusedNativeView.Refuse(device, scene, RendererKind.Native, Width, Height);
                        refused++;
                    }
                    scene.Begin();
                }
                if (between && path == "resized")
                {
                    scene.Post.RenderScale = RenderScale.FixedInternal;
                    (scene.Post.RenderWidth, scene.Post.RenderHeight) = (120, 84);
                }
                if (path == "samples changed")
                    scene.Post.Quality.AntiAliasing = between ? AntiAliasing.Msaa(4) : AntiAliasing.Off;
                bool none = between && path is "none for a frame" or "every mesh unloaded";
                stage.Draw(frame, none ? 0 : FewHulls, none ? 0 : FewGroups);
                if (between && path == "skinned part") stage.DrawSkinnedOutline();
                if (between && path is "mesh unloaded" or "every mesh unloaded")
                    unloaded.AddRange(stage.DrawUnloaded(frame, besideLiveParts: !none));
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true,
            shadows: new ShadowSettings { Mode = ShadowMode.Off }, compareBeforePixels: (managed, native, trace) =>
            {
                PairedHighlights.CompareHulls(managed, native, trace, [.. unloaded]);
                PairedHighlights.CompareOutlines(device, managed, native, trace);
                PairedOutlinePoses.Compare(managed, native, trace);
            });
        Assert.Equal(path == "refused" ? 1 : 0, refused);
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("hull")]
    [InlineData("hull queue")]
    [InlineData("grouped parts")]
    [InlineData("samples")]
    [InlineData("near wall")]
    [InlineData("close wall")]
    [InlineData("widths")]
    [InlineData("cutout")]
    [InlineData("two-sided sheet")]
    [InlineData("sizes and upscale")]
    [InlineData("dissolved part")]
    [InlineData("border over a wall")]
    [InlineData("ring on a covering wall")]
    [InlineData("two groups")]
    [InlineData("conifer")]
    [InlineData("attached parts")]
    [InlineData("attached parts reused")]
    public void HighlightFixturesHoldOnNative(string fixture)
    {
        var hulls = new SilhouetteGoldenTests();
        var outlines = new TargetOutlineGoldenTests();
        SkinnedFixturePreview.HoldOnNative("highlight_" + fixture.Replace(' ', '_'), fixture switch
        {
            "hull" => hulls.Golden3D_Silhouette_BoxHull,
            "hull queue" => hulls.Begin_clears_the_silhouette_queue,
            "grouped parts" => outlines.Golden3D_TargetOutline_GroupedPartsDrawOnlyOutsideTargetCoverage,
            "samples" => outlines.Golden3D_TargetOutline_Msaa4AndSsaa2KeepTheRimOutsideBaselineCoverage,
            "near wall" => outlines.Golden3D_TargetOutline_NearWallSuppressesTheOcclusionCutAndDestinationLeak,
            "close wall" => outlines.Golden3D_TargetOutline_MsaaCloseDepthWallReceivesNoOutlinePixels,
            "widths" => outlines.Golden3D_TargetOutline_MinimumWidthIsVisibleAndFractionalWidthAddsCoverage,
            "cutout" => outlines.Golden3D_TargetOutline_AlphaCutoutHoleIsARealSilhouetteHole,
            "two-sided sheet" => outlines.Golden3D_TargetOutline_BackfacingSheetMatchesTheModelsTwoSidedCoverage,
            "sizes and upscale" => outlines.Golden3D_TargetOutline_TouchesTheSilhouetteAtTwoSizesAndLowResolutionUpscale,
            "dissolved part" => outlines.Golden3D_TargetOutline_FullyDissolvedPartDoesNotEnlargeTheUnionEnvelope,
            "border over a wall" => outlines.Golden3D_TargetOutline_ThroughGeometryDrawsTheUnoccludedBorderOverANearWall,
            "ring on a covering wall" => outlines.Golden3D_TargetOutline_ThroughGeometryRingsATargetAWallHidesCompletely,
            "two groups" => outlines.Golden3D_TargetOutline_MultipleGroupsKeepTheirOwnGeometryAndColor,
            "conifer" => new TargetOutlinePerspectiveGoldenTests()
                .Golden3D_TargetOutline_ConiferRimTouchesItsWholeSilhouetteAsTheCameraCreeps,
            "attached parts" => () => Attached(tests => tests.Borrowed_descriptors_render_the_same_outline_as_literal_controls()),
            "attached parts reused" => () => Attached(tests =>
                tests.Reused_scene_matches_fresh_scene_after_pose_shadow_and_outline_changes()),
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);

        void Attached(Action<RigidAttachmentSetGoldenTests> run)
        {
            using var scene = new RigidAttachmentGpuScene();
            run(new RigidAttachmentSetGoldenTests(scene, output));
        }
    }
}
