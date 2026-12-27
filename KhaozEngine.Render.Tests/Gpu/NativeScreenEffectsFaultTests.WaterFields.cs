using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.NativeRendererWaterFieldTests;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    // A bathymetry that no frame has recorded yet stays for the next one, so one image more is alive.
    [NativeRendererFaultTheory]
    [InlineData("lattice", 0)]
    [InlineData("facets", 0)]
    [InlineData("first bathymetry", 1)]
    [InlineData("replaced bathymetry", 0)]
    public void ARefusedFieldUploadLeavesTheRecordedFrameAndTheRetryLoads(string upload, int kept)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, 48);
        rig.ResetsUploadPool = true;
        var scene = rig.Scene;
        var basin = new Basin(scene);
        var shore = upload == "replaced bathymetry" ? Shore(8, default, 0f) : null;
        // The device keeps upload buffers up to 256 KiB, so only a larger field asks for one of its own.
        var next = Shore(192, default, 1f);
        var lattice = Lattice(260, 260);
        var facets = Facets(200);

        // The first upload also makes what later ones share, so the second one is counted.
        Settle();
        Upload();
        Settle();
        var made = rig.Created(() => Upload());
        Settle();
        Assert.Equal(1u, made.Images);
        Assert.Equal(1u, made.Buffers);
        var recorded = rig.Pixels();
        var loaded = Live();
        foreach (var (fault, creations) in new[] { (DelayImageFailure, made.Images), (DelayBufferFailure, made.Buffers) })
            for (int creation = 1; creation <= creations; creation++)
            {
                var stats = scene.WaterOpticsStats;
                Assert.Equal(NativeRendererRefusal.AssetGpuFailure,
                    Assert.Throws<NativeRendererException>(() => Upload(fault, creation)).Reason);
                Assert.Equal(stats, scene.WaterOpticsStats);
                Assert.Equal(default, rig.Created(Record));
                Assert.Equal(recorded, rig.Pixels());
                Settle();
                Assert.Equal(loaded with { Images = loaded.Images - (uint)kept }, Live());
                Upload();
                Settle();
                Assert.Equal(loaded, Live());
            }
        rig.Close();

        // A bathymetry goes up while a view is prepared, and that view is dropped.
        void Upload(byte? fault = null, int creation = 0)
        {
            bool optics = upload is "lattice" or "facets";
            if (!optics)
            {
                scene.Begin();
                basin.Draw(Bed.None, Bed.None, next);
            }
            if (creation != 0) rig.ResetUploadBlocks();
            for (int i = 0; i < creation; i++) rig.Control(fault!.Value);
            if (optics)
                scene.UnloadWaterOpticsField(upload == "lattice" ? scene.LoadWaterOpticsField(lattice)
                    : scene.LoadWaterOpticsTriangles(facets));
            else
            {
                scene.PrepareFrame(48, 48);
                next.MarkChanged();
            }
        }

        void Record() => rig.Record(_ => basin.Draw(Bed.Lattice, Bed.Facets, shore));

        // A retired object leaves two frames later, once the GPU is done with it.
        void Settle()
        {
            for (int i = 0; i < 4; i++)
            {
                Record();
                rig.Live();
            }
        }

        (uint Images, uint DescriptorSets, uint Buffers) Live()
        {
            var live = rig.Live();
            return (live.Images, live.DescriptorSets, rig.LiveBuffers());
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("first fields", DelayDescriptorFailure, 2)]
    [InlineData("first fields", DelayPipelineFailure, 2)]
    [InlineData("other fields", DelayDescriptorFailure, 2)]
    [InlineData("other bathymetry", DelayDescriptorFailure, 3)]
    public void ARefusedFieldBindingLeavesTheRecordedFrameAndTheRetryDraws(string change, byte fault, int resources)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var idle = new Rig(gpu, 48);
        var expected = Draw(refused: 0);
        Assert.NotEqual(expected.Before, expected.After);
        for (int i = 1; i <= resources; i++)
        {
            var before = idle.Live();
            var retried = Draw(i);
            Assert.Equal(expected.Before, retried.Before);
            Assert.Equal(expected.After, retried.After);
            Assert.Equal(before, idle.Live());
        }
        idle.Close();

        (byte[] Before, byte[] After) Draw(int refused)
        {
            using var rig = new Rig(gpu, 48);
            Basin basin = new(rig.Scene), other = new(rig.Scene);
            WaterBathymetry first = Shore(8, default, 0f), second = Shore(8, default, 1f);
            rig.Record(_ => Recorded());
            var recorded = rig.Pixels();
            if (refused != 0)
            {
                rig.Scene.Begin();
                Changed();
                Assert.False(rig.TryRecordView(fault, refused));
                Assert.Equal(default, rig.Created(() => rig.Record(_ => Recorded())));
                Assert.Equal(recorded, rig.Pixels());
            }
            int made = rig.Created(fault, () => rig.Record(_ => Changed()));
            if (refused == 0) Assert.Equal(resources, made);
            var pixels = rig.Pixels();
            rig.Close();
            return (recorded, pixels);

            void Recorded()
            {
                if (change == "first fields") basin.Draw(Bed.None, Bed.None, null);
                else basin.Draw(Bed.Lattice, Bed.Facets, change == "other bathymetry" ? first : null);
            }

            void Changed()
            {
                if (change == "first fields") basin.Draw(Bed.Facets, Bed.Facets, null);
                else if (change == "other fields") other.Draw(Bed.Facets, Bed.Lattice, null);
                else basin.Draw(Bed.Facets, Bed.Facets, second);
            }
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void FieldsLiveAsLongAsManagedKeepsThem(int extent)
    {
        var managed = Walk(RendererKind.Managed);
        Assert.Equal([1, 1, 0, 0, 0, 0, 0, 0, 1, 0], managed.ConvertAll(step => step.Images));
        Assert.Equal(managed, Walk(RendererKind.Native));

        List<(int Images, WaterOpticsStats Stats)> Walk(RendererKind renderer)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, extent, renderer);
            var scene = rig.Scene;
            var basin = new Basin(scene);
            var shore = Shore(8, default, 0f);
            Settle(shore);
            uint idle = rig.Live().Images;
            List<(int, WaterOpticsStats)> steps = [];

            var extra = scene.LoadWaterOpticsField(Lattice());
            Settle(shore, extra);
            Count();
            scene.UnloadWaterOpticsField(extra);
            Count();
            Settle(shore);
            Count();
            shore.MarkChanged();
            Replace(shore);
            Replace(Shore(8, default, 1f));
            var wide = Shore(16, default, 2f);
            Replace(wide);
            Settle(null);
            Count();
            Assert.Equal(0, rig.Created(DelayImageFailure, () => Settle(wide)));
            Count();
            var last = scene.LoadWaterOpticsField(Lattice());
            Settle(wide, last);
            Count();
            // No frame draws water again, so the frames without any have to let go of the field.
            scene.UnloadWaterOpticsField(last);
            for (int i = 0; i < 4; i++)
            {
                rig.Record(_ => basin.DrawFloor());
                rig.Live();
            }
            Count();
            rig.Close();
            return steps;

            void Count() => steps.Add(((int)rig.Live().Images - (int)idle, scene.WaterOpticsStats));

            // Native gives the changed field a texture of its own, and the frame before still reads the old one.
            void Replace(WaterBathymetry field)
            {
                rig.Record(_ => basin.Draw(Bed.Lattice, Bed.Facets, field));
                if (renderer == RendererKind.Native) Assert.Equal(idle + 1, rig.Live().Images);
                Settle(field);
                Count();
            }

            void Settle(WaterBathymetry? field, WaterOpticsHandle bed = default)
            {
                for (int i = 0; i < 4; i++)
                {
                    rig.Record(_ => basin.Draw(Bed.Lattice, Bed.Facets, field, bed));
                    rig.Live();
                }
            }
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void AFieldSetLeavesWithTheFirstFrameThatDoesNotReadTheField(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        var basin = new Basin(rig.Scene);
        rig.Record(_ => basin.Draw(Bed.Lattice, Bed.Facets, null));
        var both = rig.Live();
        rig.Record(_ => basin.Draw(Bed.Lattice, Bed.None, null));
        Assert.Equal(both with { DescriptorSets = both.DescriptorSets - 1 }, rig.Live());
        rig.Record(_ => basin.Draw(Bed.Lattice, Bed.Facets, null));
        Assert.Equal(both, rig.Live());
        rig.Close();
    }

    /// <summary>A sea on the clipmap and a still pond, each over a bed of its own, and a pool that has none.</summary>
    sealed class Basin
    {
        readonly Scene3D _scene;
        readonly MeshHandle _floor;
        readonly WaterOpticsHandle _lattice, _facets;
        readonly WaterLook _still = new() { SwellAmplitude = 0f };

        internal Basin(Scene3D scene)
        {
            _scene = scene;
            var water = scene.Post.Water;
            (water.GridMode, water.SwellAmplitude, water.SwellWavelength) = (WaterGridMode.Clipmap, .03f, 3f);
            _floor = scene.LoadMesh(MeshPrimitives.Tile(8f));
            _lattice = scene.LoadWaterOpticsField(Lattice());
            _facets = scene.LoadWaterOpticsTriangles(Facets());
        }

        internal void DrawFloor() => _scene.Draw(_floor, Matrix4x4.CreateTranslation(_scene.Camera.Target - Vector3.UnitY),
            new Color(.7f, .5f, .3f));

        internal void Draw(Bed sea, Bed pond, WaterBathymetry? shore, WaterOpticsHandle lattice = default)
        {
            var at = _scene.Camera.Target;
            _scene.EffectTimeSeconds = .5f;
            _scene.Post.Water.Bathymetry = shore;
            DrawFloor();
            Water(at - Vector3.UnitX, 1.5f, null, sea);
            Water(at + new Vector3(1f, .05f, 0f), 1f, _still, pond);
            Water(at + new Vector3(0f, .1f, 1.5f), .5f, _still, Bed.None);

            void Water(Vector3 centre, float halfExtent, WaterLook? look, Bed bed) => _scene.DrawWater(new WaterPlane(
                centre.X, centre.Y, centre.Z, halfExtent, look: look, optics: bed == Bed.None ? default
                    : Bind(bed == Bed.Facets ? _facets : lattice.IsValid ? lattice : _lattice, bed, centre)));
        }
    }
}
