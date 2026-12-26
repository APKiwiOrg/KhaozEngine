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
    [NativeRendererFaultTheory]
    [InlineData("first")]
    [InlineData("replaced")]
    public void ARefusedInteriorFieldKeepsTheRecordedCutAndTheRetryDraws(string field)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48, shadows: Den.Shadows());
        var scene = rig.Scene;
        var den = new Den(scene);
        var recorded = field == "replaced" ? Den.Room(0f) : null;
        // The device keeps upload buffers up to 256 KiB, so only a larger field asks for one of its own.
        var next = Den.Room(-.5f, cells: 260);
        Settle(recorded);
        var before = rig.Pixels();
        var idle = rig.Live();
        foreach (var fault in new[] { DelayImageFailure, DelayBufferFailure })
        {
            scene.Begin();
            den.Draw(next);
            rig.Control(fault);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure,
                Assert.Throws<NativeRendererException>(() => scene.PrepareFrame(48, 48)).Reason);
            Assert.Equal(default, rig.Created(() => rig.Record(_ => den.Draw(recorded))));
            Assert.Equal(before, rig.Pixels());
            Settle(recorded);
            Assert.Equal(idle, rig.Live());
        }
        var made = rig.Created(() => rig.Record(_ => den.Draw(next)));
        Assert.Equal((1u, 1u), (made.Images, made.Buffers));
        Assert.NotEqual(before, rig.Pixels());
        rig.Close();

        void Settle(InteriorHeightField? cut) => SettleOn(rig, () => den.Draw(cut));
    }

    // One set for each of the two materials, then one for the cascades, the point faces, the hull and the outline.
    // The first cut also makes the frame set of the casters that lose texels.
    [NativeRendererFaultTheory]
    [InlineData("first", 7)]
    [InlineData("another", 6)]
    [InlineData("none", 6)]
    public void ARefusedInteriorSetKeepsTheRecordedCutAndTheRetryDraws(string next, int sets)
    {
        InteriorHeightField room = Den.Room(0f), other = Den.Room(-.5f);
        var managed = Draw(RendererKind.Managed, 0);
        var native = Draw(RendererKind.Native, 0);
        Assert.Equal(managed.Before, native.Before);
        Assert.Equal(managed.After, native.After);
        Assert.NotEqual(native.Before, native.After);
        for (int refused = 1; refused <= native.Made; refused++)
        {
            var retried = Draw(RendererKind.Native, refused);
            Assert.Equal(native.Before, retried.Before);
            Assert.Equal(native.After, retried.After);
        }
        Assert.Equal(sets, native.Made);

        (byte[] Before, byte[] After, int Made) Draw(RendererKind renderer, int refused)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer, Den.Shadows());
            var den = new Den(rig.Scene);
            SettleOn(rig, Recorded);
            var before = rig.Pixels();
            uint images = rig.Live().Images;
            if (refused != 0)
            {
                rig.Scene.Begin();
                Changed();
                Assert.False(rig.TryRecordView(DelayDescriptorFailure, refused));
                var repeated = rig.Created(() => rig.Record(_ => Recorded()));
                // The default texel never retires, so a refused step back to it leaves the material sets to this record.
                if (next != "none") Assert.Equal(default, repeated);
                Assert.Equal(before, rig.Pixels());
                SettleOn(rig, Recorded);
                Assert.Equal(images, rig.Live().Images);
            }
            int made = rig.Created(DelayDescriptorFailure, () => rig.Record(_ => Changed()));
            var after = rig.Pixels();
            SettleOn(rig, Recorded);
            Assert.Equal(before, rig.Pixels());
            Assert.Equal(images, rig.Live().Images);
            rig.Close();
            return (before, after, made);

            void Recorded() => den.Draw(next == "first" ? null : room, cut: next != "first");
            void Changed() => den.Draw(next switch { "first" => room, "another" => other, _ => null });
        }
    }

    // The last step sits every reader outside set 0 out, whose sets would keep the replaced field.
    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void AnInteriorFieldLivesAsLongAsManagedKeepsIt(int extent)
    {
        InteriorHeightField room = Den.Room(0f), same = Den.Room(-.5f), wide = Den.Room(-.25f, cells: 40);
        var managed = Walk(RendererKind.Managed);
        Assert.Equal([1, 1, 1, 0, 1, 0, 1, 0], managed);
        Assert.Equal(managed, Walk(RendererKind.Native));

        List<int> Walk(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, extent, renderer, Den.Shadows());
            var den = new Den(rig.Scene);
            SettleOn(rig, () => den.Draw(null));
            uint idle = rig.Live().Images;
            List<int> steps = [];
            foreach (var (field, readers) in new (InteriorHeightField?, bool)[] { (room, true), (same, true), (wide, true),
                         (null, true), (wide, true), (null, false), (room, false), (null, true) })
            {
                SettleOn(rig, () => den.Draw(field, readers: readers));
                steps.Add((int)rig.Live().Images - (int)idle);
            }
            rig.Close();
            return steps;
        }
    }

    // A retired object leaves two frames later, once the GPU is done with it.
    static void SettleOn(Rig rig, Action draw)
    {
        for (int i = 0; i < 4; i++)
        {
            rig.Record(_ => draw());
            rig.Live();
        }
    }

    /// <summary>A block across the edge of a room, read by both shadow maps, a hull and an outline.</summary>
    sealed class Den
    {
        readonly Scene3D _scene;
        readonly MeshHandle _floor, _box;

        internal Den(Scene3D scene)
        {
            _scene = scene;
            scene.Camera.Frame(Vector3.Zero, new Vector3(3f, 2f, 3f));
            // The cascade starts at the eye, and from the default distance it ends in front of the block.
            scene.Camera.Distance = 8f;
            _floor = scene.LoadMesh(MeshPrimitives.Tile(6f, .1f));
            _box = scene.LoadMesh(MeshPrimitives.Box());
        }

        internal static ShadowSettings Shadows() => new()
        {
            Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 1,
            PointShadows = new PointShadowSettings { FaceResolution = 64 },
        };

        internal static InteriorHeightField Room(float from, int cells = 32) => InteriorHeightFieldBuilder.Build([new InteriorVolume
        {
            Outline = [new(from, -1f), new(1.5f, -1f), new(1.5f, 1f), new(from, 1f)], FloorY = 0f, CeilingY = 2f,
        }], new InteriorWindow(new Vector2(-2f), .125f, cells), InteriorEncoding.For(0f, 2f));

        internal void Draw(InteriorHeightField? field, bool cut = true, bool readers = true)
        {
            _scene.InteriorCut = field;
            _scene.Post.Quality.Shadows.Mode = readers ? ShadowMode.ShadowMap : ShadowMode.Off;
            _scene.Draw(_floor, Matrix4x4.CreateTranslation(0f, -.6f, 0f), new Color(.5f, .6f, .5f));
            var block = Matrix4x4.CreateScale(1.2f) * Matrix4x4.CreateTranslation(0f, .1f, 0f);
            _scene.Draw(new RigidInstanceDraw(_box, block) { Tint = new Color(.8f, .5f, .3f), CutInsideInteriors = cut });
            if (!readers) return;
            _scene.AddLight(new Vector3(-.4f, 1.8f, 1.2f), new Color(1f, .8f, .6f), 5f, 1.5f, LightShadow.Static(1));
            _scene.DrawMeshSilhouette(_box, block, new Color(1f, .9f, .1f), .08f, cut);
            _scene.DrawMeshOutlineDissolved(_scene.BeginMeshOutline(new Color(.2f, 1f, .9f), 2f), _box, block, 0f,
                dissolveComplement: false, cutInsideInteriors: cut);
        }
    }
}
