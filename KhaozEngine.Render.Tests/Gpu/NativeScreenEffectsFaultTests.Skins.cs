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
    private const byte DelayBufferFailure = 114;

    // The counts are every creation of the frame, and each is refused once before the frame is let through.
    [NativeRendererFaultTheory]
    [InlineData("first", 2, 2, 2)]
    [InlineData("occluded", 2, 2, 0)]
    [InlineData("grown", 2, 2, 0)]
    public void ARefusedSkinnedFrameLeavesTheRecordedOneAndDrawsOnARetry(string frame, int buffers, int sets, int pipelines)
    {
        bool grown = frame == "grown";
        int held = grown ? 8 : 0, wanted = grown ? 9 : 4;
        var managed = Draw(RendererKind.Managed, refuse: false);
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: false));
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: true));

        byte[] Draw(RendererKind renderer, bool refuse)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            scene.Post.Hdr.Enabled = true;
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 2f, 4f));
            var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.4f, 6, 4, 3, Axis.Y);
            var mesh = scene.LoadSkinnedMesh(tube);
            // Growing skins leave a set behind for each output they were drawn on.
            foreach (bool occluded in frame switch { "first" => [false, false], "grown" => [true, false, false], _ => new[] { true, true } })
            {
                scene.Post.AmbientOcclusion.Enabled = occluded;
                rig.Record(Skins(held));
            }
            var recorded = rig.Pixels();
            var (objects, live) = (rig.Live(), rig.LiveBuffers());
            if (refuse)
                // The sets come last, because a frame that reaches them has already made its pipelines.
                foreach (var (fault, creations) in new[] { (DelayBufferFailure, buffers), (DelayPipelineFailure, pipelines),
                             (DelayDescriptorFailure, sets) })
                    for (int creation = 1; creation <= creations; creation++)
                    {
                        scene.Begin();
                        Skins(wanted)(scene);
                        Assert.False(rig.TryRecordView(fault, creation));
                        Assert.Equal((objects, live), (rig.Live(), rig.LiveBuffers()));
                        Assert.Equal(default, rig.Created(() => rig.Record(Skins(held))));
                        Assert.Equal(recorded, rig.Pixels());
                    }

            var made = rig.Created(() => rig.Record(Skins(wanted)));
            if (renderer == RendererKind.Native)
            {
                // Pipelines outlive a refused record.
                Assert.Equal(new(0, (uint)buffers, (uint)sets, refuse ? 0 : (uint)pipelines), made);
                Assert.Equal(live + (grown ? 0 : 2), rig.LiveBuffers());
            }
            var pixels = rig.Pixels();
            Assert.NotEqual(recorded, pixels);
            rig.Close();
            return pixels;

            Action<Scene3D> Skins(int count) => target =>
            {
                for (int i = 0; i < count; i++)
                    target.DrawSkinned(new SkinnedInstanceDraw(mesh, Matrix4x4.CreateTranslation(i % 3 - 1f, 0f, i / 3 - 1f))
                    {
                        Tint = new Color(.9f, .2f + i * .08f, .3f), Dissolve = i % 2 * .5f,
                    }, MotionTestScene.Bent(tube, .1f * i));
            };
        }
    }
}
