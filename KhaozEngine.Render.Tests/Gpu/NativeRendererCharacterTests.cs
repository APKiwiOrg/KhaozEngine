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
