using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;
using static KhaozEngine.Tests.Gpu.NativeRendererMotionTests;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeRendererHighlightTests
{
    // The third frame outgrows the four palettes and the 256 vertices of the first buffers. The group that draws last
    // moves on with every frame, so the masks of each kind are compared once.
    [NativeRendererCandidateTheory]
    [InlineData("ldr", false)]
    [InlineData("ldr", true)]
    [InlineData("msaa", false)]
    [InlineData("msaa", true)]
    [InlineData("upscaled", false)]
    [InlineData("upscaled", true)]
    [InlineData("origin", false)]
    [InlineData("origin", true)]
    [InlineData("later view", false)]
    [InlineData("later view", true)]
    [InlineData("combined", false)]
    [InlineData("combined", true)]
    [InlineData("arm per frame", false)]
    public void SkinnedOutlinesMatchManagedOnEveryOutput(string row, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        bool later = row == "later view", combined = row == "combined", repeatCompared = false;
        string name = $"outlined_skins_{row.Replace(' ', '_')}_{(cpuSkinning ? "cpu" : "gpu")}";
        var repeats = new Dictionary<Scene3D, RepeatView>();
        int observed = 0;
        var points = new PointShadowSettings { FaceResolution = 64, MaxShadowedLights = 2, MaxDynamicLightsPerFrame = 1 };
        PairedRendererParity.Run(device, name, Width, Height, scene =>
        {
            var stage = new HighlightStage(scene, row);
            var skins = new OutlinedSkins(scene, stage);
            return frame =>
            {
                scene.UseGpuSkinning = cpuSkinning == (row == "arm per frame" && frame % 2 == 1);
                if (later && frame == 1)
                {
                    // More poses than the first view held, so the repeat grows the buffers inside one Begin.
                    skins.DrawOutlines(frame, OutlinedSkins.ManyGroups);
                    scene.PrepareFrame(WideWidth, Height);
                    repeats[scene] = RecordRepeat(device, scene, WideWidth, Height);
                    scene.Begin();
                }
                stage.Draw(frame, hulls: 0, groups: 0);
                skins.Draw(frame, Groups(frame), lights: combined);
            };
        }, output, compareGolden: false, frames: 8, compareEveryFrame: true, repeatRender: frame => later && frame == 1,
            shadows: new ShadowSettings { Mode = combined ? ShadowMode.ShadowMap : ShadowMode.Off, ShadowMapResolution = 256, PointShadows = points },
            compareBeforePixels: (managed, native, trace) =>
            {
                repeatCompared |= CompareRepeats(device, name + "_repeat", repeats, managed, native, WideWidth, Height, output);
                int frame = observed++;
                var drawn = OutlinedSkins.DrawnBy(Groups(frame));
                Assert.Equal((drawn.Parts, drawn.Groups), PairedHighlights.CompareOutlines(device, managed, native, trace));
                int poses = PairedOutlinePoses.Compare(managed, native, trace);
                Assert.Equal(drawn.Skins, poses / (managed.UseGpuSkinning ? PairedOutlinePoses.PaletteBytes : OutlinedSkins.PoseBytes));
                int covered = PairedHighlights.Mask(native, KHAOZ_RENDER_DIAGNOSTIC_OUTLINE_COVERAGE).Count(texel => texel != 0);
                Assert.NotEqual(0, covered);
                // The first body stands half behind a wall, and its group ends the second frame.
                if (frame == 1) Assert.InRange(PairedHighlights.VisibleTexels(native), 1, covered - 1);
                Assert.Equal(row == "msaa" ? 4 : 1, native.RenderTargetSampleCount);
                Assert.Equal(row is "upscaled" or "combined", native.TemporalActive);
                if (!combined) return;
                Assert.True(native.LastShadowPassDiagnostics.SkinnedDrawCalls > 0);
                Assert.Equal(frame > 0, native.PointShadowedLights == 2);
            });
        Assert.Equal(later, repeatCompared);
        CheckValidation(device);

        static int Groups(int frame) => frame < 2 ? OutlinedSkins.FewGroups : OutlinedSkins.ManyGroups;
    }

    [NativeRendererCandidateTheory]
    [InlineData("none for a frame", false)]
    [InlineData("none for a frame", true)]
    [InlineData("skin unloaded", false)]
    [InlineData("skin unloaded", true)]
    [InlineData("dropped", false)]
    [InlineData("dropped", true)]
    [InlineData("refused", false)]
    [InlineData("refused", true)]
    [InlineData("bone index", true)]
    public void AFrameDrawsTheSkinnedOutlinesManagedDraws(string path, bool cpuSkinning)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        int refused = 0, observed = 0;
        PairedRendererParity.Run(device, $"outlined_skin_paths_{path.Replace(' ', '_')}_{(cpuSkinning ? "cpu" : "gpu")}", Width, Height, scene =>
        {
            var stage = new HighlightStage(scene, "ldr");
            var skins = new OutlinedSkins(scene, stage);
            scene.UseGpuSkinning = !cpuSkinning;
            return frame =>
            {
                bool between = frame == 1;
                if (between && path is "dropped" or "refused" or "bone index")
                {
                    stage.Draw(frame + 5, hulls: 0, groups: 0);
                    skins.Draw(frame + 5, OutlinedSkins.ManyGroups);
                    if (path == "refused" && scene.LastFrameRenderer == RendererKind.Native) RefusedNativeView.Request(scene);
                    if (path == "bone index") skins.DrawUnposable();
                    scene.PrepareFrame(Width, Height);
                    if (path != "dropped" && scene.LastFrameRenderer == RendererKind.Native)
                    {
                        if (path == "refused") RefusedNativeView.Refuse(device, scene, RendererKind.Native, Width, Height);
                        else skins.AssertRefused(Refusal(device, scene, Width, Height));
                        refused++;
                    }
                    scene.Begin();
                }
                stage.Draw(frame, hulls: 0, groups: 0);
                skins.Draw(frame, between && path == "none for a frame" ? 0 : OutlinedSkins.FewGroups);
                if (between && path == "skin unloaded") skins.DrawUnloaded(frame);
            };
        }, output, compareGolden: false, frames: 3, compareEveryFrame: true,
            shadows: new ShadowSettings { Mode = ShadowMode.Off }, compareBeforePixels: (managed, native, trace) =>
            {
                bool between = observed++ == 1;
                var (parts, _, groups) = OutlinedSkins.DrawnBy(between && path == "none for a frame" ? 0 : OutlinedSkins.FewGroups);
                int beside = between && path == "skin unloaded" ? 1 : 0;
                Assert.Equal((parts + beside, groups + beside), PairedHighlights.CompareOutlines(device, managed, native, trace));
                PairedOutlinePoses.Compare(managed, native, trace);
            });
        Assert.Equal(path is "refused" or "bone index" ? 1 : 0, refused);
        CheckValidation(device);
    }

    // The fixtures of one arm alone have one row.
    [NativeRendererCandidateTheory]
    [InlineData("rigid and skinned parts", false)]
    [InlineData("rigid and skinned parts", true)]
    [InlineData("covered body", false)]
    [InlineData("covered body", true)]
    [InlineData("wall", false)]
    [InlineData("wall", true)]
    [InlineData("partial dissolve", false)]
    [InlineData("partial dissolve", true)]
    [InlineData("dissolve through geometry", false)]
    [InlineData("dissolve through geometry", true)]
    [InlineData("cutout", false)]
    [InlineData("cutout", true)]
    [InlineData("cutout metric", false)]
    [InlineData("cutout metric", true)]
    [InlineData("golden", false)]
    [InlineData("golden", true)]
    [InlineData("reused scene", true)]
    [InlineData("bent pose", false)]
    [InlineData("bent pose", true)]
    [InlineData("outline without a body", false)]
    [InlineData("outline without a body", true)]
    [InlineData("rest body in a bent outline", false)]
    [InlineData("rest body in a bent outline", true)]
    [InlineData("both arms", true)]
    [InlineData("reused poses", true)]
    [InlineData("garment", false)]
    [InlineData("garment", true)]
    public void SkinnedOutlineFixturesHoldOnNative(string fixture, bool gpuSkinning)
    {
        SkinnedFixturePreview.HoldOnNative($"outlined_{fixture.Replace(' ', '_')}_{(gpuSkinning ? "gpu" : "cpu")}", fixture switch
        {
            "rigid and skinned parts" => Outline(tests => tests.Mixed_rigid_and_skinned_parts_have_no_internal_stroke(gpuSkinning)),
            "covered body" => Outline(tests => tests.Outline_never_replaces_ordinary_target_coverage(gpuSkinning)),
            "wall" => Outline(tests => tests.Opaque_wall_suppresses_default_outline_without_an_occlusion_cut_line(gpuSkinning)),
            "partial dissolve" => Outline(tests =>
                tests.Partial_dissolve_changes_visible_external_border_without_interior_dither_strokes(gpuSkinning)),
            "dissolve through geometry" => Outline(tests =>
                tests.Through_geometry_partial_dissolve_uses_the_full_envelope(gpuSkinning)),
            "cutout" => Outline(tests =>
                tests.Skinned_alpha_cutout_hole_is_absent_from_body_and_is_an_outline_hole(gpuSkinning)),
            "cutout metric" => Outline(tests =>
                tests.Cutout_metric_rejects_unrelated_rim_inside_the_transparent_center(gpuSkinning)),
            "golden" => Outline(tests =>
            {
                if (gpuSkinning) tests.Golden3D_SkinnedTargetOutline_Gpu();
                else tests.Golden3D_SkinnedTargetOutline_Cpu();
            }),
            "reused scene" => Outline(tests =>
                tests.Reused_scene_matches_a_fresh_scene_after_outline_configuration_changes()),
            "bent pose" => Pose(tests => tests.Bent_outline_follows_bent_pose_and_not_rest_pose(gpuSkinning)),
            "outline without a body" => Pose(tests => tests.Outline_only_submission_draws_the_bent_silhouette(gpuSkinning)),
            "rest body in a bent outline" => Pose(tests =>
                tests.Ordinary_rest_pose_and_bent_outline_use_only_their_own_poses(gpuSkinning)),
            "both arms" => Pose(tests => tests.Cpu_and_gpu_bent_outline_frames_match()),
            "reused poses" => Pose(tests => tests.Reused_pose_scene_matches_a_fresh_scene_after_pose_and_path_changes()),
            "garment" => Garment,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);

        static Action Outline(Action<SkinnedTargetOutlineGoldenTests> run) => () =>
        {
            using var scene = new SkinnedTargetOutlineScene();
            run(new SkinnedTargetOutlineGoldenTests(scene));
        };

        static Action Pose(Action<SkinnedTargetOutlinePoseGoldenTests> run) => () =>
        {
            using var scene = new SkinnedTargetOutlineScene();
            run(new SkinnedTargetOutlinePoseGoldenTests(scene));
        };

        void Garment()
        {
            // MoltenVK leaves stale memory where a discarded fragment is a pixel's only one, with either renderer.
            using var scene = new SkinnedAttachmentGpuScene { Backdrop = true };
            var tests = new SkinnedAttachmentSetGoldenTests(scene, output);
            foreach (float complement in new[] { 0f, 1f })
                tests.Target_outline_matches_direct_skinned_control_with_nonempty_coverage(gpuSkinning, complement);
        }
    }
}
