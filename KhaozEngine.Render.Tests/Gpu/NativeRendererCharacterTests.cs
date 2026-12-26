using System;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed partial class NativeRendererCharacterTests(ITestOutputHelper output)
{
    // The rows with outlines stand with the highlights, and those of one skinned path with the skins and their shadows.
    [NativeRendererCandidateTheory]
    [InlineData("parts at rest")]
    [InlineData("posed parts")]
    [InlineData("moving parts")]
    [InlineData("parts without a shadow")]
    [InlineData("replaced mesh")]
    [InlineData("replaced caller")]
    [InlineData("reused garment")]
    public void AttachmentSetsHoldOnNative(string fixture) =>
        SkinnedFixturePreview.HoldOnNative("attached_" + fixture.Replace(' ', '_'), fixture switch
        {
            "parts at rest" or "posed parts" => Parts(tests =>
                tests.Five_independent_parts_and_two_materials_match_literal_baked_node_controls(fixture == "posed parts")),
            "moving parts" => Parts(tests => tests.Independently_moving_each_part_changes_its_own_screen_coverage()),
            "parts without a shadow" => Parts(tests =>
                tests.Shadow_omission_matches_controls_and_removes_real_cast_shadow_pixels()),
            "replaced mesh" or "replaced caller" => Parts(tests => tests
                .Mesh_revision_or_caller_incarnation_replacement_starts_new_motion_history(fixture == "replaced caller")),
            "reused garment" => ReusedGarment,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
        }, output);

    // Scenes of the lit world and of the temporal resolve that could not run before skins and dissolves drew.
    [NativeRendererCandidateTheory]
    [InlineData("blob under its caster")]
    [InlineData("blob after its caster left")]
    [InlineData("emissive skin")]
    [InlineData("crowded lamps on a GPU skin")]
    [InlineData("crowded lamps on a CPU skin")]
    [InlineData("caster that vanishes")]
    [InlineData("caster that stays")]
    [InlineData("moving casters, hard")]
    [InlineData("moving casters, soft")]
    [InlineData("caster gone before its row")]
    [InlineData("casters in an aged scene")]
    [InlineData("half dissolved prop")]
    [InlineData("half dissolved prop, fine history")]
    public void ScenesThatWaitedForCharactersHoldOnNative(string fixture)
    {
        int[] ownKeys = [];
        Action run;
        switch (fixture)
        {
            case "blob under its caster":
                run = new BlobShadowReceiverGoldenTests().Blob_shadow_is_not_painted_on_its_casters_body;
                break;
            case "blob after its caster left":
                run = new BlobDecalGhostHoleGoldenTests().A_departed_character_leaves_no_hole_in_the_next_frames_blob;
                break;
            case "emissive skin":
                run = new MaterialEmissiveGoldenTests(output)
                    .Emissive_IsLightThatLightsAndShadowsDoNotScale_OnRigidAndSkinned_Golden;
                break;
            case "crowded lamps on a GPU skin" or "crowded lamps on a CPU skin":
                run = () =>
                {
                    using var scene = new ManyPointLightsScene();
                    new ManyPointLightsGpuTests(scene).Every_other_receiver_keeps_its_only_contributing_light_when_it_is_queued_last(
                        fixture.Contains("GPU", StringComparison.Ordinal)
                            ? ManyPointLightsScene.Surface.GpuSkinned : ManyPointLightsScene.Surface.CpuSkinned);
                };
                break;
            case "caster that vanishes":
                (run, ownKeys) = (new ShadowDepthDirtySkipGpuTests().Vanished_skinned_caster_takes_its_shadow_off_the_reused_atlas, [1]);
                break;
            case "caster that stays":
                (run, ownKeys) = (new ShadowDepthDirtySkipGpuTests().Skinned_caster_never_skips, [0, 1]);
                break;
            case "moving casters, hard" or "moving casters, soft":
                run = Lamps(tests => tests.MovingMixedCastersMatchFullRedrawThroughFallbackGrowthAndMobilityChanges(
                    fixture.EndsWith("soft", StringComparison.Ordinal) ? PointShadowFilter.Soft : PointShadowFilter.Hard));
                break;
            case "caster gone before its row":
                run = Lamps(tests => tests.DisappearanceClearsCombinedFallbackDepthBeforeTransientSampling());
                break;
            case "casters in an aged scene":
                run = Lamps(tests => tests.AgedSharedSceneMatchesFreshAfterLayerAndFilterChanges());
                break;
            case "half dissolved prop" or "half dissolved prop, fine history":
                run = () => new TemporalStabilityGpuTests(new TemporalStabilityRuns(), output)
                    .APropHeldAtHalfDissolveConvergesToASteadyPartialCoverage(
                        fixture.EndsWith("history", StringComparison.Ordinal) ? TemporalHistoryDetail.Fine : TemporalHistoryDetail.Display);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fixture));
        }
        SkinnedFixturePreview.HoldOnNative(fixture.Replace(" ", "_").Replace(",", ""), run, output, ownKeys);

        Action Lamps(Action<RigidPointShadowGpuTests> draw) => () =>
        {
            using var scene = new RigidPointShadowScene();
            draw(new RigidPointShadowGpuTests(scene, output));
        };
    }

    Action Parts(Action<RigidAttachmentSetGoldenTests> run) => () =>
    {
        using var scene = new RigidAttachmentGpuScene();
        run(new RigidAttachmentSetGoldenTests(scene, output));
    };

    void ReusedGarment()
    {
        // MoltenVK leaves stale memory where a discarded fragment is a pixel's only one, with either renderer.
        using var scene = new SkinnedAttachmentGpuScene { Backdrop = true };
        new SkinnedAttachmentSetGoldenTests(scene, output).Reused_scene_matches_fresh_after_pose_and_flag_changes();
    }
}
