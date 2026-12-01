using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Attachments;
using KhaozEngine.Attachments.Render3D;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Attachments;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>The skinned paths through the real <see cref="Scene3D"/> frame once it allocates the motion target: what
/// the CPU-skinned draws bind at the scene's bind sites, and what each GPU-skinned caster's last-frame slot holds.</summary>
public sealed class MotionTargetSkinnedWiringTests
{
    static RecordingGpuCommandList Frame(MotionTestScene harness, Action<Scene3D> queue)
    {
        harness.Scene.Begin();
        queue(harness.Scene);
        harness.Scene.PrepareFrame();
        var cl = new RecordingGpuCommandList(new NullGpuCommandList()) { CapturePayloads = true, CaptureBindings = true };
        harness.Scene.RenderInternal(cl, MotionTestScene.Width, MotionTestScene.Height, harness.Target);
        return cl;
    }

    // The frames below queue no rigid instances, so these are exactly the CPU-skinned draws.
    static RecordingGpuCommandList.DrawBindings[] ModelDraws(RecordingGpuCommandList cl) =>
        cl.Bindings.Where(d => d.Pipeline is FakePipeline { Request: { } r }
            && r.Program?.Id is "model.rigid" or "model.rigid-dissolve" or "model.cpu-skinned-motion" or "model.cpu-skinned-dissolve-motion").ToArray();

    static FakeGraphicsPipelineRequest Request(RecordingGpuCommandList.DrawBindings draw) =>
        ((FakePipeline)draw.Pipeline!).Request!.Value;

    [Theory]
    [InlineData(4, 4, "model.cpu-skinned-motion", "model.cpu-skinned-dissolve-motion")]
    [InlineData(5, 5, "model.cpu-skinned-motion/visibility4", "model.cpu-skinned-dissolve-motion/visibility4")]
    [InlineData(8, 5, "model.cpu-skinned-motion/visibility4", "model.cpu-skinned-dissolve-motion/visibility4")]
    public void CpuSkinnedDrawsBindTheirTemporalVariantsThroughTheScenesBindSitesAndTheBasePipelinesOtherwise(
        int maxColorAttachments, int outputs, string plain, string dissolve)
    {
        using var harness = new MotionTestScene(maxColorAttachments);
        Scene3D scene = harness.Scene;
        scene.UseGpuSkinning = false;
        SkinnedMeshHandle tube = harness.LoadTube(out SkinnedGltfMesh mesh);
        // Plain, dissolving, plain: the pass binds before its loop, switches to dissolve, then switches back, so all
        // three of its bind sites run.
        void Queue(Scene3D s)
        {
            s.DrawSkinned(new SkinnedInstanceDraw(tube, Matrix4x4.Identity) { Motion = MotionKey.From(1) }, mesh.RestPose);
            var dissolving = new SkinnedInstanceDraw(tube, Matrix4x4.CreateTranslation(.5f, 0f, 0f))
            {
                Dissolve = .5f,
                DissolveEdgeWidth = .1f,
                Motion = MotionKey.From(2),
            };
            s.DrawSkinned(dissolving, mesh.RestPose);
            s.DrawSkinned(new SkinnedInstanceDraw(tube, Matrix4x4.CreateTranslation(-.5f, 0f, 0f)), mesh.RestPose);
        }

        using RecordingGpuCommandList off = Frame(harness, Queue);
        RecordingGpuCommandList.DrawBindings[] baseDraws = ModelDraws(off);
        Assert.Equal(new[] { "model.rigid", "model.rigid-dissolve", "model.rigid" },
            baseDraws.Select(d => MotionTargetPrograms.Name(Request(d))).ToArray());
        Assert.All(baseDraws, draw =>
        {
            MotionTargetPrograms.AssertLayout(Request(draw), 3);
            Assert.Single(Request(draw).Description.ResourceLayouts);
            Assert.Equal(new uint[] { 0 }, draw.Sets.Keys.Order().ToArray());
            Assert.Equal(new uint[] { 0, 1 }, draw.VertexBuffers.Keys.Order().ToArray());
        });

        scene.ForceTemporalForTests = true;
        using RecordingGpuCommandList on = Frame(harness, Queue);
        ModelMotionResources motion = scene.MotionResourcesForTests!;
        RecordingGpuCommandList.DrawBindings[] temporalDraws = ModelDraws(on);
        Assert.Equal(new[] { plain, dissolve, plain },
            temporalDraws.Select(d => MotionTargetPrograms.Name(Request(d))).ToArray());
        Assert.All(temporalDraws, draw =>
        {
            MotionTargetPrograms.AssertLayout(Request(draw), outputs);
            Assert.Equal(2, Request(draw).Description.ResourceLayouts.Length);
            Assert.Equal(new uint[] { 0, 1 }, draw.Sets.Keys.Order().ToArray());
            Assert.Same(motion.FrameSet, draw.Sets[1].Set);
            Assert.Equal(0u, draw.Sets[1].Item2);
            Assert.Equal(new uint[] { 0, 1, 2 }, draw.VertexBuffers.Keys.Order().ToArray());
            Assert.Same(motion.CpuPrevious, draw.VertexBuffers[2]);
        });
    }

    // Slot s of the last-frame image: its world matrix, then its first `bones` palette entries.
    static (Matrix4x4 World, Matrix4x4[] Bones) Slot(byte[] image, uint slot, int bones)
    {
        ReadOnlySpan<byte> window = image.AsSpan((int)(slot * SkinnedMotionPalette.SlotBytes));
        return (MemoryMarshal.Read<Matrix4x4>(window),
            MemoryMarshal.Cast<byte, Matrix4x4>(window.Slice(64, bones * 64)).ToArray());
    }

    static Matrix4x4[] Composed(Matrix4x4[] pose, SkinnedGltfMesh mesh) =>
        pose.Select((joint, b) => SkinningMath.Compose(joint, mesh.InverseBind[b])).ToArray();

    [Fact]
    public void A_keyed_attachment_motion_draw_keeps_the_previous_swing_palette()
    {
        using var rig = new OutfitRig();
        using var harness = new MotionTestScene();
        Scene3D scene = harness.Scene;
        scene.ForceTemporalForTests = true;
        using var cache = new AttachmentSetCache(scene, rig.Source);
        AttachmentMeshRef reference = rig.Source.Mesh("chain.glb", SkinnedAttachmentGlbFixture.Chained().Build());
        const string key = "chain.json";
        string hash = rig.Source.Add(key, AttachmentSetJson.Write(SkinnedAttachmentBindingTests.ChainSet(reference)));
        BoundAttachmentSet set = cache.Get(key, hash).Bind(rig.Map, rig.Body);
        WornMotion motion = set.CreateMotion(null);
        var template = new RigidInstanceDraw(default, Matrix4x4.Identity);
        var draws = new AttachmentDraw[1];
        var model = Matrix4x4.Identity;

        void StepAndWrite()
        {
            for (int i = 0; i < 8; i++) motion.Step(rig.Skeleton, rig.Palette, model, 1f / 60f);
            Assert.Equal(1, set.WriteDraws(motion, rig.Skeleton, rig.Palette, model, rig.Key, template, draws));
        }

        StepAndWrite();
        AttachmentDraw first = Assert.Single(draws);
        Matrix4x4[] firstPose = first.BoneMatrices.ToArray();
        Frame(harness, s => set.Queue(motion, rig.Skeleton, rig.Palette, model, rig.Key)).Dispose();
        StepAndWrite();
        AttachmentDraw current = Assert.Single(draws);
        Assert.Equal(first.Skinned.Motion, current.Skinned.Motion);
        Assert.NotEqual(MotionKey.None, current.Skinned.Motion);
        Assert.NotEqual(firstPose[0], current.BoneMatrices.Span[0]);
        using RecordingGpuCommandList second = Frame(harness, s => set.Queue(motion, rig.Skeleton, rig.Palette, model, rig.Key));
        Assert.Equal(current.Skinned.Motion, scene.GpuSkinnedMotionForTests(0));

        SkinnedGltfMesh mesh = scene.SkinnedSourceSnapshotForTests(current.Skinned.Mesh);
        var range = (GpuBufferRange)((FakeResourceSet)scene.MotionResourcesForTests!.SkinnedPalette.Set).Resources[1];
        RecordingGpuCommandList.Upload upload = Assert.Single(second.Uploads, u => ReferenceEquals(u.Buffer, range.Buffer));
        (_, Matrix4x4[] previousBones) = Slot(upload.Data!, 0, mesh.BoneCount);
        Assert.Equal(Composed(firstPose, mesh), previousBones);
        Assert.NotEqual(mesh.InverseBind[0] * current.BoneMatrices.Span[0], previousBones[0]);
    }

    [Fact]
    public void EachGpuSkinnedCasterPacksLastFrameAtItsOwnSlotReducedAgainstThisFramesOrigin()
    {
        using var harness = new MotionTestScene();
        Scene3D scene = harness.Scene;
        scene.ForceTemporalForTests = true;
        SkinnedMeshHandle tube = harness.LoadTube(out SkinnedGltfMesh mesh);   // three bones
        SkinnedGltfMesh fourBoneMesh = SkinnedMeshBuilder.BuildTube(0.22f, 1.5f, 6, 4, 4, Axis.Y);
        SkinnedMeshHandle fourBones = scene.LoadSkinnedMesh(fourBoneMesh);
        MotionKey body = MotionKey.From(21), moved = MotionKey.From(22);
        Matrix4x4 lastWorld = Matrix4x4.CreateTranslation(.5f, 0f, -.25f), world = Matrix4x4.CreateTranslation(.75f, 0f, -.25f);
        Matrix4x4[] lastPose = MotionTestScene.Bent(mesh, .2f), pose = MotionTestScene.Bent(mesh, .6f);
        Matrix4x4[] fourBonePose = MotionTestScene.Bent(fourBoneMesh, .4f);

        scene.RenderOrigin = new Vector3(128f, 0f, 0f);
        Frame(harness, s =>
        {
            s.DrawSkinned(new SkinnedInstanceDraw(tube, lastWorld) { Motion = body }, lastPose);
            s.DrawSkinned(new SkinnedInstanceDraw(tube, lastWorld) { Motion = moved }, lastPose);
        }).Dispose();

        // One grid cell on, which history carries across, so the pack must reduce against THIS frame's origin.
        scene.RenderOrigin = new Vector3(256f, 0f, 0f);
        using RecordingGpuCommandList second = Frame(harness, s =>
        {
            // Far above the view and casting no shadow: culled, so submission 0 takes no slot and the keyed draws'
            // slots differ from their submission indices.
            s.DrawSkinned(new SkinnedInstanceDraw(tube, Matrix4x4.CreateTranslation(0f, 500f, 0f)), lastPose);
            s.DrawSkinned(new SkinnedInstanceDraw(tube, world) { Motion = body }, pose);
            // The key now draws a mesh with another bone count, so its last palette no longer fits.
            s.DrawSkinned(new SkinnedInstanceDraw(fourBones, world) { Motion = moved }, fourBonePose);
        });
        Assert.True(scene.RenderOriginActive);
        Assert.NotNull(scene.PreviousFrameView);
        Assert.Equal(1, scene.CulledSkinnedInstances);
        Assert.Equal((body, moved), (scene.GpuSkinnedMotionForTests(0), scene.GpuSkinnedMotionForTests(1)));

        var range = (GpuBufferRange)((FakeResourceSet)scene.MotionResourcesForTests!.SkinnedPalette.Set).Resources[1];
        RecordingGpuCommandList.Upload upload = Assert.Single(second.Uploads, u => ReferenceEquals(u.Buffer, range.Buffer));
        byte[] image = upload.Data!;

        (Matrix4x4 bodyWorld, Matrix4x4[] bodyBones) = Slot(image, 0, 3);
        Assert.Equal(Matrix4x4.CreateTranslation(.5f - 256f, 0f, -.25f), bodyWorld);   // last world, this origin
        Assert.Equal(Composed(lastPose, mesh), bodyBones);                               // last palette
        Assert.NotEqual(Composed(pose, mesh), bodyBones);

        (Matrix4x4 movedWorld, Matrix4x4[] movedBones) = Slot(image, 1, 4);
        Assert.Equal(Matrix4x4.CreateTranslation(.75f - 256f, 0f, -.25f), movedWorld);  // this frame's own world
        Assert.Equal(Composed(fourBonePose, fourBoneMesh), movedBones);                 // and its own palette
    }
}
