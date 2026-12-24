using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // The counts are every creation of the first frame that draws the wanted highlights, and each is refused once.
    // Between two refusals the held ones are drawn again without a creation. A pipeline outlives the record that made it,
    // so the refusals of the pipelines come first and each of them finds the one before in place.
    [NativeRendererFaultTheory]
    [InlineData("first", 1, 0, 2, 1)]
    [InlineData("grown", 1, 0, 1, 0)]
    public void ARefusedHighlightLeavesNothingBehindAndTheRetryDraws(string frame, int buffers, int images, int sets, int pipelines)
    {
        int held = frame == "grown" ? 4 : 0, wanted = held + 1;
        var managed = Draw(RendererKind.Managed);
        var native = Draw(RendererKind.Native);
        Assert.Equal(managed.Count, native.Count);
        for (int i = 0; i < native.Count; i++) Assert.Equal(managed[i], native[i]);

        List<byte[]> Draw(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            scene.Camera.Frame(Vector3.Zero, new Vector3(3f, 2f, 3f));
            var box = scene.LoadMesh(MeshPrimitives.Box(.7f));
            var shots = new List<byte[]>();
            for (int i = 0; i < 3; i++) rig.Record(Highlights(held));
            var live = (rig.Live(), rig.LiveBuffers());
            if (renderer == RendererKind.Native)
                foreach (var (fault, creations) in new[] { (DelayPipelineFailure, pipelines), (DelayBufferFailure, buffers),
                             (DelayImageFailure, images), (DelayDescriptorFailure, sets) })
                    for (int creation = 1; creation <= creations; creation++)
                    {
                        scene.Begin();
                        Highlights(wanted)(scene);
                        Assert.False(rig.TryRecordView(fault, fault == DelayPipelineFailure ? Math.Min(creation, 2) : creation));
                        Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
                        Assert.Equal(default, rig.Created(() => rig.Record(Highlights(held))));
                    }

            var used = rig.Created(() => rig.Record(Highlights(wanted)));
            shots.Add(rig.Pixels());
            if (renderer == RendererKind.Native)
                Assert.Equal(new(checked((uint)images), checked((uint)buffers), checked((uint)sets), 0), used);
            rig.Record(Highlights(held));
            shots.Add(rig.Pixels());
            Assert.NotEqual(shots[0], shots[1]);
            // A replaced buffer leaves with the sets that name it.
            if (renderer == RendererKind.Native && held != 0) Assert.Equal(live, (rig.Live(), rig.LiveBuffers()));
            rig.Close();
            return shots;

            Action<Scene3D> Highlights(int count) => target =>
            {
                for (int i = 0; i < 5; i++) target.Draw(box, Place(i), new Color(.2f, .5f, .3f + i * .1f));
                for (int i = 0; i < count; i++) target.DrawMeshSilhouette(box, Place(i), new Color(.9f, .2f + i * .15f, .1f, .8f), .12f);
            };
        }

        static Matrix4x4 Place(int index) => Matrix4x4.CreateRotationY(index * .5f)
            * Matrix4x4.CreateTranslation(index % 3 * 1.1f - 1.1f, 0f, index / 3 * 1.2f - .6f);
    }
}
