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
    // The counts are every creation of the first frame with one more skin, and each is refused once. The rigid parts keep
    // eight slots and the masks alive from the first frame on. The skin has a group of its own, whose uniform is made last,
    // so a refusal also finds the poses grown. A pipeline outlives the record that made it, so those refusals come first.
    [NativeRendererFaultTheory]
    [InlineData("first", false, 2, 2, 2)]
    [InlineData("first", true, 2, 1, 0)]
    [InlineData("grown", false, 2, 2, 0)]
    [InlineData("grown", true, 2, 1, 0)]
    public void ARefusedOutlinePoseLeavesTheRecordedOnesAndDrawsOnARetry(string frame, bool cpuSkinning, int buffers, int sets, int pipelines)
    {
        // Four tubes of 52 vertices fill the four palettes and the 256 vertices of the first buffers.
        int held = frame == "grown" ? 4 : 0;
        var managed = Draw(RendererKind.Managed, refuse: false);
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: false));
        Assert.Equal(managed, Draw(RendererKind.Native, refuse: true));

        byte[] Draw(RendererKind renderer, bool refuse)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            scene.UseGpuSkinning = !cpuSkinning;
            scene.Camera.Frame(Vector3.Zero, new Vector3(4f, 2f, 4f));
            var box = scene.LoadMesh(MeshPrimitives.Box(.5f));
            var tube = SkinnedMeshBuilder.BuildTube(.3f, 1.4f, 12, 4, 3, Axis.Y);
            var mesh = scene.LoadSkinnedMesh(tube);
            rig.Record(Outlines(rigid: 8, skins: 0, oneMore: false));
            for (int i = 0; i < 2; i++) rig.Record(Outlines(rigid: 3, held, oneMore: false));
            var recorded = rig.Pixels();
            var live = (Objects: rig.Live(), Buffers: rig.LiveBuffers());
            if (refuse)
                foreach (var (fault, creations) in new[] { (DelayPipelineFailure, pipelines), (DelayBufferFailure, buffers),
                             (DelayDescriptorFailure, sets) })
                    for (int creation = 1; creation <= creations; creation++)
                    {
                        scene.Begin();
                        Outlines(rigid: 3, held, oneMore: true)(scene);
                        Assert.False(rig.TryRecordView(fault, creation));
                        Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
                        Assert.Equal(default, rig.Created(() => rig.Record(Outlines(rigid: 3, held, oneMore: false))));
                        Assert.Equal(recorded, rig.Pixels());
                    }

            var made = rig.Created(() => rig.Record(Outlines(rigid: 3, held, oneMore: true)));
            var pixels = rig.Pixels();
            Assert.NotEqual(recorded, pixels);
            // The buffer of the held poses leaves with the set that names it, and the uniform of the group stays with its own.
            uint keptBuffers = held == 0 ? (uint)buffers : 1, keptSets = held == 0 ? (uint)sets : 1;
            if (renderer == RendererKind.Native)
            {
                Assert.Equal(new(0, (uint)buffers, (uint)sets, refuse ? 0 : (uint)pipelines), made);
                Assert.Equal((live.Objects with { DescriptorSets = live.Objects.DescriptorSets + keptSets }, live.Buffers + keptBuffers),
                    (rig.Live(), rig.LiveBuffers()));
            }
            rig.Close();
            return pixels;

            Action<Scene3D> Outlines(int rigid, int skins, bool oneMore) => target =>
            {
                var group = target.BeginMeshOutline(new Color(.2f, 1f, .9f, .9f), 2f);
                for (int i = 0; i < rigid; i++) target.DrawMeshOutline(group, box, Matrix4x4.CreateTranslation(i * .4f - 1.4f, 0f, -.8f));
                for (int i = 0; i < skins; i++) Skin(i);
                if (!oneMore) return;
                group = target.BeginMeshOutline(new Color(1f, .8f, .1f), 1.5f);
                Skin(skins);

                void Skin(int index) => target.DrawSkinnedOutline(group, mesh, MotionTestScene.Bent(tube, .1f * index),
                    Matrix4x4.CreateTranslation(1.4f - index * .6f, 0f, 1f));
            };
        }
    }
}
