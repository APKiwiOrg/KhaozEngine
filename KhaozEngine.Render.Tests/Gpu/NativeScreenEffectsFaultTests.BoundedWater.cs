using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeScreenEffectsFaultTests
{
    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void ARefusedWaterDomainLeavesItsMeshWithoutOneAndTheRetryLoads(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        rig.ResetsUploadPool = true;
        var scene = rig.Scene;
        var pools = new BoundedPools(scene);
        // Larger than the small upload blocks free here, so its upload creates one beside the domain.
        const int Buffers = 2;
        byte[] domain = WaterSurfaceDomain.Encode(BoundedWaterMeshes.Star(6000));
        var flat = BoundedWaterMeshes.Flat(3f, 6, 0f);
        Settle();
        var recorded = rig.Pixels();
        uint buffers = rig.LiveBuffers();

        var mesh = scene.LoadMesh(flat);
        Assert.Equal(Buffers, rig.Created(DelayBufferFailure, () => scene.LoadWaterDomain(mesh, domain)));
        rig.Record(_ => pools.Draw(mesh));
        var expected = rig.Pixels();
        Assert.NotEqual(recorded, expected);
        for (int creation = 1; creation <= Buffers; creation++)
        {
            scene.UnloadMesh(mesh);
            Settle();
            Assert.Equal(buffers, rig.LiveBuffers());
            mesh = scene.LoadMesh(flat);
            rig.ResetUploadBlocks();
            for (int i = 0; i < creation; i++) rig.Control(DelayBufferFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure,
                Assert.Throws<NativeRendererException>(() => scene.LoadWaterDomain(mesh, domain)).Reason);
            rig.Record(_ =>
            {
                Assert.Throws<ArgumentException>(() => pools.Draw(mesh));
                pools.Draw(1);
            });
            Assert.Equal(recorded, rig.Pixels());

            scene.LoadWaterDomain(mesh, domain);
            rig.Record(_ => pools.Draw(mesh));
            Assert.Equal(expected, rig.Pixels());
        }
        rig.Close();

        // A retired object leaves two frames later, once the GPU is done with it.
        void Settle()
        {
            for (int i = 0; i < 4; i++)
            {
                rig.Record(_ => pools.Draw(1));
                rig.Live();
            }
        }
    }

    // The slots and the transforms take a buffer each. The sets are the one of all water and one per domain.
    [NativeRendererFaultTheory]
    [InlineData(false, DelayBufferFailure, 2)]
    [InlineData(false, DelayDescriptorFailure, 3)]
    [InlineData(false, DelayPipelineFailure, 1)]
    [InlineData(true, DelayBufferFailure, 2)]
    [InlineData(true, DelayDescriptorFailure, 3)]
    public void ARefusedSurfaceResourceKeepsTheRecordedFrameAndTheRetryMatchesManaged(bool later, byte fault, int creations)
    {
        var managed = Draw(RendererKind.Managed, refused: 0);
        var expected = Draw(RendererKind.Native, refused: 0);
        Assert.True(PairedPixelComparison.Compare(0, 0, managed.Before, expected.Before, 48, 48).Passed);
        Assert.True(PairedPixelComparison.Compare(0, 0, managed.After, expected.After, 48, 48).Passed);
        Assert.NotEqual(expected.Before, expected.After);
        for (int i = 1; i <= creations; i++)
        {
            var retried = Draw(RendererKind.Native, i);
            Assert.Equal(expected.Before, retried.Before);
            Assert.Equal(expected.After, retried.After);
            Assert.Equal(expected.Live, retried.Live);
        }

        (byte[] Before, byte[] After, (Rig.LiveObjects, uint) Live) Draw(RendererKind renderer, int refused)
        {
            using var gpu = OpenForOneRenderer();
            using var rig = new Rig(gpu, 48, renderer);
            var pools = new BoundedPools(rig.Scene);
            int first = later ? 1 : 0;
            rig.Record(_ => pools.Draw(first));
            var before = rig.Pixels();
            if (refused != 0)
            {
                rig.Scene.Begin();
                pools.Draw(5);
                Assert.False(rig.TryRecordView(fault, refused));
                Assert.Equal(default, rig.Created(() => rig.Record(_ => pools.Draw(first))));
                Assert.Equal(before, rig.Pixels());
            }
            int made = rig.Created(fault, () => rig.Record(_ => pools.Draw(5)));
            if (renderer == RendererKind.Native && refused == 0) Assert.Equal(creations, made);
            var after = rig.Pixels();
            for (int i = 0; i < 4; i++)
            {
                rig.Record(_ => pools.Draw(5));
                rig.Live();
            }
            var live = (rig.Live(), rig.LiveBuffers());
            rig.Close();
            return (before, after, live);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(48)]
    public void ADomainSetLeavesWithTheFirstFrameThatDoesNotReadTheDomain(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        using var rig = new Rig(gpu, extent);
        var pools = new BoundedPools(rig.Scene);
        rig.Record(_ => pools.Draw(2));
        var both = rig.Live();
        rig.Record(_ => pools.Draw(1));
        Assert.Equal(both with { DescriptorSets = both.DescriptorSets - 1 }, rig.Live());
        rig.Record(_ => pools.Draw(2));
        Assert.Equal(both, rig.Live());
        rig.Close();
    }

    /// <summary>Bounded surfaces of two meshes in turn over a floor, without any plane.</summary>
    sealed class BoundedPools(Scene3D scene)
    {
        readonly MeshHandle _floor = scene.LoadMesh(MeshPrimitives.Tile(8f));
        readonly BoundedWaterMeshes _meshes = BoundedWaterMeshes.Load(scene);
        readonly WaterLook _still = new() { SwellAmplitude = 0f }, _waves = new() { SwellAmplitude = .03f, SwellWavelength = 3f };

        internal void Draw(int surfaces)
        {
            DrawFloor();
            for (int i = 0; i < surfaces; i++)
                Surface(i % 2 == 0 ? _meshes.Cut : _meshes.Raised, i, i % 3 == 0 ? _waves : _still);
        }

        internal void Draw(MeshHandle mesh)
        {
            Surface(mesh, 0, _still);
            DrawFloor();
        }

        void DrawFloor()
        {
            scene.EffectTimeSeconds = .5f;
            scene.Draw(_floor, Matrix4x4.CreateTranslation(scene.Camera.Target - Vector3.UnitY), new Color(.7f, .5f, .3f));
        }

        void Surface(MeshHandle mesh, int place, WaterLook look) => scene.DrawWater(new WaterSurfaceMesh(mesh, default,
            Matrix4x4.CreateScale(.6f, 1f, .6f) * Matrix4x4.CreateRotationY(place)
                * Matrix4x4.CreateTranslation(scene.Camera.Target + new Vector3(.4f * place - .8f, .1f * place, .3f * place - .5f)), look));
    }
}
