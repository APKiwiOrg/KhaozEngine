using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    sealed record SkinMotionShot(TemporalDiagnostics State, byte[] Pixels, MotionTargetReadback Motion);

    static SkinMotionShot Shoot(Rig rig) =>
        new(rig.Scene.LastTemporalDiagnostics, rig.Pixels(), SkinnedFixturePreview.ReadMotion(rig.Scene));

    static void RequireSameShots(List<SkinMotionShot> managed, List<SkinMotionShot> native)
    {
        Assert.Equal(managed.Count, native.Count);
        for (int i = 0; i < native.Count; i++)
        {
            Assert.Equal(managed[i].State, native[i].State);
            PairedSkinMotion.RequireSameBits(managed[i].Motion, native[i].Motion);
            Assert.Equal(managed[i].Pixels, native[i].Pixels);
        }
    }

    // The counts are every creation of the first frame that writes the motion of the wanted skins, and each is refused once.
    // Frames without motion have drawn that many before, so the only new buffer is the one of their last poses. The large
    // stream of the last row needs an upload buffer too, which is not refused, as in the frames without motion.
    // Between two refusals a smaller frame reads the skins that were submitted for the refused one.
    [NativeRendererFaultTheory]
    [InlineData("first", false, 1, 3, 2)]
    [InlineData("first", true, 1, 1, 2)]
    [InlineData("grown", false, 1, 1, 0)]
    [InlineData("grown", true, 2, 0, 0)]
    public void ARefusedSkinMotionLeavesTheLastPosesForTheRetry(string frame, bool cpuSkinning, int buffers, int sets, int pipelines)
    {
        bool grown = frame == "grown";
        // Nine skins outgrow the last palettes, and 65 tubes the last positions.
        int held = grown ? 8 : 0, wanted = !grown ? 4 : cpuSkinning ? 65 : 9;
        RequireSameShots(Draw(RendererKind.Managed), Draw(RendererKind.Native));

        List<SkinMotionShot> Draw(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            bool native = renderer == RendererKind.Native;
            scene.UseGpuSkinning = !cpuSkinning;
            scene.Post.Hdr.Enabled = true;
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 2f, 4f));
            var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.4f, 15, 4, 3, Axis.Y);
            var mesh = scene.LoadSkinnedMesh(tube);
            var box = scene.LoadMesh(MeshPrimitives.Box(.4f));
            var shots = new List<SkinMotionShot>();
            int step = 0;
            Settle(wanted);
            uint still = rig.LiveBuffers();
            scene.ForceTemporalForTests = true;
            Settle(held);
            var (objects, live) = (rig.Live(), rig.LiveBuffers());
            // The sets come last, because a frame that reaches them has already made its pipelines.
            foreach (var (fault, creations) in new[] { (DelayBufferFailure, 1), (DelayPipelineFailure, pipelines),
                         (DelayDescriptorFailure, sets) })
                for (int creation = 1; creation <= creations; creation++)
                {
                    long recorded = scene.LastTemporalDiagnostics.FrameIndex;
                    scene.Begin();
                    Skins(wanted)(scene);
                    if (native)
                    {
                        Assert.False(rig.TryRecordView(fault, creation));
                        Assert.Equal((objects, live), (rig.Live(), rig.LiveBuffers()));
                        Assert.Equal(recorded, scene.LastTemporalDiagnostics.FrameIndex);
                    }
                    var made = rig.Created(() => rig.Record(Skins(held)));
                    if (native) Assert.Equal(default, made);
                    shots.Add(Shoot(rig));
                }

            // The packet of a refused record is recorded again as it is.
            scene.Begin();
            Skins(wanted)(scene);
            if (native) Assert.False(rig.TryRecordView(DelayBufferFailure));
            var used = rig.Created(() => rig.RecordView());
            shots.Add(Shoot(rig));
            if (native)
                Assert.Equal(new(0, (uint)buffers, (uint)sets, (uint)(sets == 0 ? Math.Min(pipelines, 1) : 0)), used);
            for (int i = 0; i < 2; i++)
            {
                rig.Record(Skins(wanted));
                shots.Add(Shoot(rig));
            }
            // A set of the other output would keep a replaced buffer alive.
            if (native) Assert.Equal(live + (grown ? 0 : 1), rig.LiveBuffers());

            // A frame without motion lets go of the last poses.
            scene.ForceTemporalForTests = false;
            for (int i = 0; i < 2; i++) rig.Record(Skins(held));
            if (native) Assert.Equal(still, rig.LiveBuffers());
            rig.Close();
            return shots;

            // Skins leave a set behind for each output they were drawn on.
            void Settle(int count)
            {
                foreach (bool occluded in new[] { true, false, false })
                {
                    scene.Post.AmbientOcclusion.Enabled = occluded;
                    rig.Record(Skins(count));
                }
            }

            Action<Scene3D> Skins(int count) => target =>
            {
                int at = step++;
                target.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(at % 5 * .1f - 1f, 0f, 1f)) { Motion = MotionKey.From(1) });
                for (int i = 0; i < count; i++)
                    target.DrawSkinned(new SkinnedInstanceDraw(mesh,
                        Matrix4x4.CreateTranslation(i % 9 * .25f - 1f + at % 3 * .1f, 0f, i / 9 * .25f - 1f))
                    {
                        Tint = new Color(.9f, .2f + i % 9 * .08f, .3f), Dissolve = i % 2 * .5f, Motion = MotionKey.From((ulong)i + 1),
                    }, MotionTestScene.Bent(tube, .1f * i + .05f * at));
            };
        }
    }

    // A device with four color attachments writes motion without the lit visibility, which has programs of its own.
    [NativeRendererFaultTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFourAttachmentDeviceWritesSkinMotionLikeManaged(bool cpuSkinning)
    {
        RequireSameShots(Draw(RendererKind.Managed), Draw(RendererKind.Native));

        List<SkinMotionShot> Draw(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer(LimitColorAttachments);
            Assert.Equal(4, gpu.GpuDevice.Capabilities.MaxColorAttachments);
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            scene.UseGpuSkinning = !cpuSkinning;
            var stage = new NativeRendererSkinMotionTests.Stage(scene, "motion", TemporalUpscale.Native, fine: false);
            var shots = new List<SkinMotionShot>();
            for (int frame = 0; frame < 4; frame++)
            {
                rig.Record(_ => stage.Draw(frame));
                shots.Add(Shoot(rig));
            }
            rig.Close();
            return shots;
        }
    }
}
