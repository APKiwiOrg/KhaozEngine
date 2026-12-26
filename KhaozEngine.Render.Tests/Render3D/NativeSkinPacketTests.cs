using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_block_kind;
using static KhaozEngine.Native.Interop.khaoz_render_outline_part_kind;
using static KhaozEngine.Native.Interop.khaoz_render_rigid_flags;

namespace KhaozEngine.Tests.Render3D;

public sealed class NativeSkinPacketTests
{
    [Theory]
    [InlineData("bone")]
    [InlineData("mesh")]
    [InlineData("world")]
    [InlineData("tint")]
    [InlineData("emissive")]
    [InlineData("specular")]
    [InlineData("dissolve")]
    [InlineData("edge width")]
    [InlineData("edge color")]
    [InlineData("complement")]
    [InlineData("motion key")]
    [InlineData("caster opt-out")]
    [InlineData("shadow only")]
    [InlineData("inverted shadow")]
    [InlineData("skinning arm")]
    public void EachPartOfASkinReachesTheDigest(string change)
    {
        using var harness = new MotionTestScene();
        Scene3D scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        SkinnedMeshHandle tube = harness.LoadTube(out SkinnedGltfMesh mesh);
        SkinnedMeshHandle twin = scene.LoadSkinnedMesh(mesh);
        var skin = new SkinnedInstanceDraw(tube, Matrix4x4.Identity)
        {
            Tint = Color.White, Material = new Material(Color.Black, .25f, 32f), Dissolve = .25f, DissolveEdgeWidth = .125f,
        };
        ulong original = Digest(skin, mesh.RestPose);
        Assert.Equal(original, Digest(skin, mesh.RestPose));

        Matrix4x4[] pose = [.. mesh.RestPose];
        if (change == "bone") pose[^1] *= Matrix4x4.CreateTranslation(0f, 0f, .5f);
        if (change == "skinning arm") scene.UseGpuSkinning = !scene.UseGpuSkinning;
        SkinnedInstanceDraw changed = change switch
        {
            "mesh" => skin with { Mesh = twin },
            "world" => skin with { Model = Matrix4x4.CreateTranslation(.5f, 0f, 0f) },
            "tint" => skin with { Tint = new Color(1f, .5f, 1f) },
            "emissive" => skin with { Material = new Material(Color.White, .25f, 32f) },
            "specular" => skin with { Material = new Material(Color.Black, .25f, 64f) },
            "dissolve" => skin with { Dissolve = .5f },
            "edge width" => skin with { DissolveEdgeWidth = .25f },
            "edge color" => skin with { DissolveEdgeColor = new Color(1f, 0f, 0f) },
            "complement" => skin with { DissolveComplement = 1f },
            "motion key" => skin with { Motion = MotionKey.From(7) },
            "caster opt-out" => skin with { CastsShadows = false },
            "shadow only" => skin with { ShadowOnly = true },
            "inverted shadow" => skin with { InvertShadowDissolve = true },
            _ => skin,
        };
        Assert.NotEqual(original, Digest(changed, pose));

        ulong Digest(SkinnedInstanceDraw draw, Matrix4x4[] bones)
        {
            scene.ResetCaptureFrameIndexForTests();
            scene.Begin();
            scene.DrawSkinned(draw, bones);
            scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);
            return Assert.IsType<ulong>(scene.LastManagedPacketDigest);
        }
    }

    [Fact]
    public void SkinnedRowsFollowTheRigidFlagsAndCarryOnlyTheBonesOfTheirMesh()
    {
        using var harness = new MotionTestScene();
        Scene3D scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        var three = SkinnedMeshBuilder.BuildTube(.2f, 1f, 4, 4, 3, Axis.Y);
        var two = SkinnedMeshBuilder.BuildTube(.2f, 1f, 4, 4, 2, Axis.Y);
        SkinnedMeshHandle first = scene.LoadSkinnedMesh(three), second = scene.LoadSkinnedMesh(two), stale = scene.LoadSkinnedMesh(three);
        Matrix4x4[] bent = MotionTestScene.Bent(three, .3f);

        scene.Begin();
        scene.DrawSkinned(new SkinnedInstanceDraw(first, Matrix4x4.Identity) { Motion = MotionKey.From(1) }, bent);
        scene.DrawSkinned(new SkinnedInstanceDraw(stale, Matrix4x4.Identity), three.RestPose);
        scene.UnloadSkinnedMesh(stale);
        scene.DrawSkinned(new SkinnedInstanceDraw(second, Matrix4x4.Identity)
            { ShadowOnly = true, InvertShadowDissolve = true, Motion = MotionKey.From(2) }, two.RestPose);
        scene.DrawSkinned(new SkinnedInstanceDraw(first, Matrix4x4.CreateTranslation(1000f, 0f, 0f)) { CastsShadows = false }, three.RestPose);
        scene.ForceTemporalForTests = true;
        scene.DrawSkinned(new SkinnedInstanceDraw(second, Matrix4x4.Identity) { Motion = MotionKey.From(3) }, two.RestPose);
        scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);

        var rows = Block<khaoz_render_skinned_instance>(scene, KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES);
        Assert.Equal([first.Index, second.Index, first.Index, second.Index], rows.Select(row => (int)row.mesh_key));
        Assert.Equal([1ul, 2ul, 0ul, 3ul], rows.Select(row => row.motion_key));
        Assert.Equal([(0u, 3u), (3u, 2u), (5u, 3u), (8u, 2u)], rows.Select(row => (row.first_bone, row.bone_count)));
        Assert.Equal(
        [
            KHAOZ_RENDER_RIGID_CASTS_SHADOWS | KHAOZ_RENDER_RIGID_SKIP_MOTION_WRITE,
            KHAOZ_RENDER_RIGID_CASTS_SHADOWS | KHAOZ_RENDER_RIGID_SHADOW_ONLY | KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE,
            KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED,
            KHAOZ_RENDER_RIGID_CASTS_SHADOWS,
        ], rows.Select(row => (khaoz_render_rigid_flags)row.flags));

        Matrix4x4[] composed =
        [
            .. Composed(three, bent), .. Composed(two, two.RestPose), .. Composed(three, three.RestPose), .. Composed(two, two.RestPose),
        ];
        Assert.Equal(composed, Block<Matrix4x4>(scene, KHAOZ_RENDER_BLOCK_BONE_PALETTE));

        scene.Begin();
        scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);
        Assert.Empty(Block<khaoz_render_skinning_settings>(scene, KHAOZ_RENDER_BLOCK_SKINNING_SETTINGS));
    }

    [Fact]
    public void ThePacketAfterAFrameThatWasNeverDrawnCarriesTheSkinsOfThatFrame()
    {
        using var harness = new MotionTestScene();
        Scene3D scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        scene.ForceTemporalForTests = true;
        SkinnedMeshHandle tube = harness.LoadTube(out SkinnedGltfMesh mesh), stale = scene.LoadSkinnedMesh(mesh);
        Matrix4x4[] bent = MotionTestScene.Bent(mesh, .3f);
        var skin = new SkinnedInstanceDraw(tube, Matrix4x4.CreateTranslation(1f, 0f, 0f)) { Motion = MotionKey.From(1) };

        scene.Begin();
        scene.DrawSkinned(skin with { Motion = MotionKey.None }, mesh.RestPose);
        scene.DrawSkinned(skin with { Motion = MotionKey.From(3), ShadowOnly = true }, mesh.RestPose);
        scene.DrawSkinned(skin with { Mesh = stale, Motion = MotionKey.From(2) }, mesh.RestPose);
        scene.UnloadSkinnedMesh(stale);
        scene.DrawSkinned(skin, bent);
        Latch();
        // The pose of a keyed skin outlives its mesh.
        Assert.Equal([0ul, 3ul, 2ul, 1ul], Rows(KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES).Select(row => row.motion_key));
        Assert.Empty(Rows(KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS));

        scene.Begin();
        Latch();
        var missed = Rows(KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS);
        Assert.Equal([(2ul, 0u, 3u), (1ul, 3u, 3u)], missed.Select(row => (row.motion_key, row.first_bone, row.bone_count)));
        Assert.Equal([.. Composed(mesh, mesh.RestPose), .. Composed(mesh, bent)], Block<Matrix4x4>(scene, KHAOZ_RENDER_BLOCK_PREVIOUS_BONES));

        // The frame in between submitted nothing, so there is nothing left to carry.
        scene.Begin();
        Latch();
        Assert.Empty(Rows(KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS));

        void Latch() => scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);

        khaoz_render_skinned_instance[] Rows(khaoz_render_block_kind kind) => Block<khaoz_render_skinned_instance>(scene, kind);
    }

    [Fact]
    public void OutlinedSkinsCarryTheirOwnPosesAndTheArmWithoutABody()
    {
        using var harness = new MotionTestScene();
        Scene3D scene = harness.Scene;
        scene.EnableManagedFrameDigestCapture();
        scene.UseGpuSkinning = false;
        var three = SkinnedMeshBuilder.BuildTube(.2f, 1f, 4, 4, 3, Axis.Y);
        var two = SkinnedMeshBuilder.BuildTube(.2f, 1f, 4, 4, 2, Axis.Y);
        SkinnedMeshHandle first = scene.LoadSkinnedMesh(three), second = scene.LoadSkinnedMesh(two);
        MeshHandle box = scene.LoadMesh(MeshPrimitives.Box());
        Matrix4x4[] bent = MotionTestScene.Bent(three, .3f);

        scene.Begin();
        scene.DrawSkinned(new SkinnedInstanceDraw(first, Matrix4x4.Identity), three.RestPose);
        var group = scene.BeginMeshOutline(Color.White, 2f);
        scene.DrawSkinnedOutline(group, second, two.RestPose, Matrix4x4.Identity);
        scene.DrawMeshOutline(group, box, Matrix4x4.Identity);
        scene.DrawSkinnedOutline(group, first, bent, Matrix4x4.Identity);
        scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);
        Assert.Equal(
        [
            (KHAOZ_RENDER_OUTLINE_SKINNED, 0u, 2u), (KHAOZ_RENDER_OUTLINE_RIGID, 0u, 0u), (KHAOZ_RENDER_OUTLINE_SKINNED, 2u, 3u),
        ], Block<khaoz_render_outline_part>(scene, KHAOZ_RENDER_BLOCK_OUTLINE_PARTS)
            .Select(row => ((khaoz_render_outline_part_kind)row.kind, row.first_bone, row.bone_count)));
        Assert.Equal([.. Composed(two, two.RestPose), .. Composed(three, bent)], Block<Matrix4x4>(scene, KHAOZ_RENDER_BLOCK_OUTLINE_BONES));
        Assert.Equal(Composed(three, three.RestPose), Block<Matrix4x4>(scene, KHAOZ_RENDER_BLOCK_BONE_PALETTE));

        scene.Begin();
        scene.DrawSkinnedOutline(first, bent, Matrix4x4.Identity, Color.White, 2f);
        scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);
        Assert.Empty(Block<khaoz_render_skinned_instance>(scene, KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES));
        Assert.Equal(1u, Assert.Single(Block<khaoz_render_skinning_settings>(scene, KHAOZ_RENDER_BLOCK_SKINNING_SETTINGS)).cpu_skinning);

        scene.Begin();
        scene.DrawMeshOutline(box, Matrix4x4.Identity, Color.White, 2f);
        scene.LatchFrameView(MotionTestScene.Width, MotionTestScene.Height);
        Assert.Empty(Block<Matrix4x4>(scene, KHAOZ_RENDER_BLOCK_OUTLINE_BONES));
        Assert.Empty(Block<khaoz_render_skinning_settings>(scene, KHAOZ_RENDER_BLOCK_SKINNING_SETTINGS));
    }

    static Matrix4x4[] Composed(SkinnedGltfMesh mesh, Matrix4x4[] pose) =>
        [.. pose.Select((joint, bone) => SkinningMath.Compose(joint, mesh.InverseBind[bone]))];

    static unsafe T[] Block<T>(Scene3D scene, khaoz_render_block_kind kind) where T : unmanaged
    {
        ReadOnlySpan<byte> packet = scene.LastManagedFramePacket;
        var header = MemoryMarshal.Read<khaoz_render_packet_header>(packet);
        var blocks = MemoryMarshal.Cast<byte, khaoz_render_packet_block>(
            packet.Slice((int)header.header_size, (int)header.block_count * sizeof(khaoz_render_packet_block)));
        foreach (var block in blocks)
            if (block.kind == (uint)kind)
                return MemoryMarshal.Cast<byte, T>(packet.Slice((int)block.offset, (int)block.size)).ToArray();
        return [];
    }
}
