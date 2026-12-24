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
    // The first frame makes the four masks and the multisampled twins of three of them.
    [NativeRendererFaultTheory]
    [InlineData("first", 3, 7, 7, 4)]
    [InlineData("grown", 2, 0, 3, 0)]
    [InlineData("another group", 1, 0, 2, 0)]
    public void ARefusedHighlightLeavesNothingBehindAndTheRetryDraws(string frame, int buffers, int images, int sets, int pipelines)
    {
        int parts = frame switch { "first" => 0, "grown" => 4, _ => 3 };
        var held = (Hulls: frame == "first" ? 0 : 4, Parts: parts, Cutout: false);
        var wanted = held with { Hulls = frame == "another group" ? 4 : held.Hulls + 1, Cutout = true };
        var managed = Draw(RendererKind.Managed);
        var native = Draw(RendererKind.Native);
        Assert.Equal(managed.Count, native.Count);
        for (int i = 0; i < native.Count; i++) Assert.Equal(managed[i], native[i]);

        List<byte[]> Draw(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var scene = rig.Scene;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Msaa(4);
            scene.Camera.Frame(Vector3.Zero, new Vector3(3f, 2f, 3f));
            var box = scene.LoadMesh(MeshPrimitives.Box(.7f));
            const int texels = AlphaCutoutShadowGpuTests.TexN;
            var sheet = scene.LoadMesh(MeshPrimitives.Box(.9f), new Scene3D.SurfaceMaps(
                scene.LoadTexture(AlphaCutoutShadowGpuTests.CenterBandAlbedo(), texels, texels), alphaCutoff: .5f));
            var shots = new List<byte[]>();
            for (int i = 0; i < 3; i++) rig.Record(Highlights(held));
            var live = (Objects: rig.Live(), Buffers: rig.LiveBuffers());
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
            // A replaced buffer leaves with the sets that name it, and the set of a cut out part with its frame.
            var (keptBuffers, keptSets) = frame switch { "first" => (3u, 6u), "grown" => (0u, 0u), _ => (1u, 1u) };
            if (renderer == RendererKind.Native)
                Assert.Equal((new Rig.LiveObjects(live.Objects.Images + (uint)images, live.Objects.DescriptorSets + keptSets),
                    live.Buffers + keptBuffers), (rig.Live(), rig.LiveBuffers()));
            rig.Close();
            return shots;

            Action<Scene3D> Highlights((int Hulls, int Parts, bool Cutout) drawn) => target =>
            {
                for (int i = 0; i < 5; i++) target.Draw(box, Place(i), new Color(.2f, .5f, .3f + i * .1f));
                target.Draw(sheet, Place(5), new Color(.7f, .6f, .2f));
                for (int i = 0; i < drawn.Hulls; i++)
                    target.DrawMeshSilhouette(box, Place(i), new Color(.9f, .2f + i * .15f, .1f, .8f), .12f);
                if (drawn == default) return;
                var group = target.BeginMeshOutline(new Color(.2f, 1f, .9f, .9f), 2f);
                for (int i = 0; i < drawn.Parts; i++) target.DrawMeshOutline(group, box, Place(i));
                if (!drawn.Cutout) return;
                if (frame == "another group") group = target.BeginMeshOutline(new Color(1f, .8f, .1f, 1f), 1.5f);
                target.DrawMeshOutline(group, sheet, Place(5));
            };
        }

        static Matrix4x4 Place(int index) => Matrix4x4.CreateRotationY(index * .5f)
            * Matrix4x4.CreateTranslation(index % 3 * 1.1f - 1.1f, 0f, index / 3 * 1.2f - .6f);
    }
}
