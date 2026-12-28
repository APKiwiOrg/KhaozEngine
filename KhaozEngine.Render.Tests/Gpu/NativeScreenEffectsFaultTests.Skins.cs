using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData("lights")]
    [InlineData("keyed draws")]
    public void AReplacedFrameBufferLeavesWithTheSetOfTheArmThatSitsOut(string grown)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48);
        var scene = rig.Scene;
        bool keyed = grown == "keyed draws";
        scene.ForceTemporalForTests = keyed;
        var box = scene.LoadMesh(MeshPrimitives.Box(.1f));
        var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.4f, 4, 4, 3, Axis.Y);
        var mesh = scene.LoadSkinnedMesh(tube);
        Record(gpuSkinning: true, many: false);
        Record(gpuSkinning: false, many: false);
        uint buffers = rig.LiveBuffers();

        // The last transforms of new keys arrive in the second frame.
        Record(gpuSkinning: false, many: true);
        Record(gpuSkinning: false, many: true);
        Assert.Equal(buffers, rig.LiveBuffers());
        rig.Close();

        void Record(bool gpuSkinning, bool many) => rig.Record(_ =>
        {
            scene.UseGpuSkinning = gpuSkinning;
            for (int i = 0; keyed && i < (many ? 65 : 1); i++)
                scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(i * .03f - 1f, 0f, 1f)) { Motion = MotionKey.From((ulong)i + 1) });
            for (int i = 0; !keyed && i < (many ? 33 : 17); i++) scene.AddLight(new Vector3(i * .06f - 1f, 1.5f, 1f), Color.White, 3f, .4f);
            scene.DrawSkinned(new SkinnedInstanceDraw(mesh, Matrix4x4.Identity), MotionTestScene.Bent(tube, .1f));
        });
    }

    // The counts are every creation of the frame, and each is refused once before the frame is let through. The upload buffer
    // of a large stream is not refused, because the recording it ends takes a pooled upload buffer along, nor the sets of a
    // grown light list, because the list stays when they are.
    [NativeRendererFaultTheory]
    [InlineData("first", false, 2, 2, 2)]
    [InlineData("occluded", false, 2, 2, 0)]
    [InlineData("grown", false, 2, 2, 0)]
    [InlineData("grown lights", false, 1, 3, 0)]
    [InlineData("first", true, 2, 0, 1)]
    [InlineData("occluded", true, 2, 0, 0)]
    [InlineData("grown", true, 3, 0, 0)]
    public void ARefusedSkinnedFrameLeavesTheRecordedOneAndDrawsOnARetry(string frame, bool cpuSkinning, int buffers, int sets, int pipelines)
    {
        bool lights = frame == "grown lights", grown = lights || frame == "grown";
        // A first deformed stream holds 64 instances and 4096 vertices. 65 tubes outgrow both and need an upload buffer of their own.
        // The light list doubles from 16 and keeps its first buffer.
        int held = grown ? 8 : 0, wanted = lights ? held : !grown ? 4 : cpuSkinning ? 65 : 9;
        var managed = Draw(RendererKind.Managed, refuse: false);
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: false));
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: true));

        byte[] Draw(RendererKind renderer, bool refuse)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            rig.ResetsUploadPool = true;
            var scene = rig.Scene;
            scene.UseGpuSkinning = !cpuSkinning;
            scene.Post.Hdr.Enabled = true;
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 2f, 4f));
            var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.4f, 15, 4, 3, Axis.Y);
            var mesh = scene.LoadSkinnedMesh(tube);
            // Growing skins leave a set behind for each output they were drawn on.
            foreach (bool occluded in frame switch { "first" => [false, false], "occluded" => [true, true], _ => new[] { true, false, false } })
            {
                scene.Post.AmbientOcclusion.Enabled = occluded;
                rig.Record(Skins(held));
            }
            var recorded = rig.Pixels();
            var (objects, live) = (rig.Live(), rig.LiveBuffers());
            if (refuse)
                // The sets come last, because a frame that reaches them has already made its pipelines.
                foreach (var (fault, creations) in new[] { (DelayBufferFailure, Math.Min(buffers, 2)), (DelayPipelineFailure, pipelines),
                             (DelayDescriptorFailure, lights ? 0 : sets) })
                    for (int creation = 1; creation <= creations; creation++)
                    {
                        scene.Begin();
                        Skins(wanted, lights)(scene);
                        Assert.False(rig.TryRecordView(fault, creation));
                        Assert.Equal((objects, live), (rig.Live(), rig.LiveBuffers()));
                        Assert.Equal(default, rig.Created(() => rig.Record(Skins(held))));
                        Assert.Equal(recorded, rig.Pixels());
                    }

            var made = rig.Created(() => rig.Record(Skins(wanted, lights)));
            if (renderer == RendererKind.Native)
            {
                // Pipelines outlive a refused record, so only the last one refused is still missing when no set follows it.
                Assert.Equal(new(0, (uint)buffers, (uint)sets, refuse ? (uint)(sets == 0 ? Math.Min(pipelines, 1) : 0) : (uint)pipelines), made);
                Assert.Equal(live + (grown ? 0 : 2), rig.LiveBuffers());
            }
            var pixels = rig.Pixels();
            Assert.NotEqual(recorded, pixels);
            rig.Close();
            return pixels;

            Action<Scene3D> Skins(int count, bool manyLights = false) => target =>
            {
                for (int i = 0; lights && i < (manyLights ? 33 : 17); i++)
                    target.AddLight(new Vector3(i * .06f - 1f, 1.5f, 1f), Color.White, 3f, .4f);
                for (int i = 0; i < count; i++)
                    target.DrawSkinned(new SkinnedInstanceDraw(mesh, Matrix4x4.CreateTranslation(i % 9 * .25f - 1f, 0f, i / 9 * .25f - 1f))
                    {
                        Tint = new Color(.9f, .2f + i % 9 * .08f, .3f), Dissolve = i % 2 * .5f,
                    }, MotionTestScene.Bent(tube, .1f * i));
            };
        }
    }
}
