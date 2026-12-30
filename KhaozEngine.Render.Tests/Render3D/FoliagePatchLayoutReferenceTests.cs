using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Holds the native layout and packing to the C# code they replaced.</summary>
public sealed class FoliagePatchLayoutReferenceTests
{
    public enum Frame { Absolute, Anchored, AbsoluteRoots }

    // Five meshes: two share a preparation order, two share a slot across generations, one is flat and one is gone.
    static FoliageMeshFacts Meshes(MeshHandle mesh) => (mesh.Index, mesh.Generation) switch
    {
        (1, 1) => new(new MeshBounds(new(-.4f, 0f, -.3f), new(.4f, 1.3f, .3f)), .5f, Order: 7),
        (2, 1) => new(new MeshBounds(new(-.2f, -.1f, -.2f), new(.3f, .7f, .25f)), 0f, Order: 7),
        (2, 2) => new(new MeshBounds(new(-1.1f, 0f, -.9f), new(.8f, 2.7f, 1.2f)), .25f, Order: 3),
        (3, 1) => new(new MeshBounds(new(-.5f, .2f, -.5f), new(.5f, .2f, .5f)), .1f, Order: 11),
        _ => default,
    };

    static readonly MeshHandle[] Handles = [new(1), new(2), new(2, 2), new(3), new(9)];

    static readonly FoliageMotionProfile[] Profiles =
        [default, new(.3f, .15f, .4f, .035f), new(0f, 0f, 0f, 0f), new(4f, 1f, 4f, .25f)];

    static (FoliageInstance[] Instances, Vector2[] Roots, RenderAnchor? Anchor) Scatter(Frame frame, int seed)
    {
        var random = new Random(seed);
        float[] edges = [0f, -0f, 8f, -8f, 7.9999995f, -8.000001f];
        float[] ranks = [0f, .25f, .25f, .5f, .9999999f];
        RenderAnchor? anchor = frame == Frame.Absolute ? null : new RenderAnchor(3_000_000_001, 12, -5_000_000_003);
        var instances = new FoliageInstance[3000];
        var roots = new Vector2[frame == Frame.AbsoluteRoots ? instances.Length : 0];
        for (int i = 0; i < instances.Length; i++)
        {
            float Along() => (i % 11) switch
            {
                0 => edges[random.Next(edges.Length)],
                1 when frame == Frame.Absolute => (random.Next(2) == 0 ? 1e7f : -3e7f) + random.Next(64),
                _ => (float)(random.NextDouble() * 96 - 48),
            };
            var root = new Vector3(Along(), (float)(random.NextDouble() * 6 - 3), Along());
            Matrix4x4 transform = Matrix4x4.CreateScale((float)(random.NextDouble() + .3), (float)(random.NextDouble() + .3),
                    (float)(random.NextDouble() + .3)) *
                Matrix4x4.CreateFromYawPitchRoll((float)(random.NextDouble() * 6.3), (float)(random.NextDouble() - .5),
                    (float)(random.NextDouble() - .5)) *
                Matrix4x4.CreateTranslation(root);
            float rank = i % 3 == 0 ? ranks[random.Next(ranks.Length)] : (float)(random.NextDouble() * .999);
            instances[i] = new(Handles[random.Next(Handles.Length)], transform, rank,
                Profiles[random.Next(Profiles.Length)], random.Next(3) == 0);
            if (roots.Length != 0)
                roots[i] = new((float)((double)anchor!.Value.X + root.X), (float)((double)anchor.Value.Z + root.Z));
        }
        return (instances, roots, anchor);
    }

    [Theory]
    [InlineData(Frame.Absolute, 8f)]
    [InlineData(Frame.Absolute, 4f)]
    [InlineData(Frame.Anchored, 8f)]
    [InlineData(Frame.AbsoluteRoots, 8f)]
    public void NativeLayoutMatchesTheManagedReference(Frame frame, float patchSize)
    {
        (FoliageInstance[] instances, Vector2[] roots, RenderAnchor? anchor) = Scatter(frame, 2449);
        var expected = ManagedFoliageLayoutReference.Build(instances, Meshes, patchSize, anchor, roots);

        FoliagePatchLayout actual = FoliagePatchLayout.BuildPacked(instances, Meshes, out var packed, patchSize, anchor, roots);

        Assert.NotEmpty(expected.Patches);
        Assert.True(expected.Instances.Length < instances.Length, "The scatter must hold instances of the absent mesh.");
        Assert.Equal(expected.InputOrder, actual.InputOrder);
        Assert.Equal(expected.Instances, actual.Instances);
        Assert.Equal(MemoryMarshal.AsBytes(expected.Packed.AsSpan()).ToArray(), MemoryMarshal.AsBytes(packed.AsSpan()).ToArray());
        Assert.Equal(expected.Patches.Length, actual.Patches.Length);
        for (int i = 0; i < actual.Patches.Length; i++)
        {
            FoliagePatch wanted = expected.Patches[i], found = actual.Patches[i];
            Assert.Equal(wanted with { Bounds = found.Bounds }, found);
            AssertCovers(wanted.Bounds, found.Bounds);
        }
    }

    // A bound may only grow, by rounding, so no patch is culled that the managed bounds kept.
    static void AssertCovers(in MeshBounds managed, in MeshBounds native)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            float low = managed.Min[axis], high = managed.Max[axis];
            Assert.InRange(native.Min[axis], low - Slack(low), low);
            Assert.InRange(native.Max[axis], high, high + Slack(high));
        }

        static float Slack(float value)
        {
            float magnitude = MathF.Max(MathF.Abs(value), 64f);
            return (MathF.BitIncrement(magnitude) - magnitude) * 4f;
        }
    }

    [Fact]
    public void EmptyAndWhollyAbsentBatchesLayOutNothing()
    {
        foreach (FoliageInstance[] input in new FoliageInstance[][] { [], [new(new MeshHandle(9), Matrix4x4.Identity, .1f)] })
        {
            FoliagePatchLayout layout = FoliagePatchLayout.BuildPacked(input, Meshes, out var packed);
            Assert.Empty(layout.Instances);
            Assert.Empty(layout.Patches);
            Assert.Empty(layout.InputOrder);
            Assert.Empty(packed);
        }
    }

    public enum Fault
    {
        RankOne, RankNegative, RankNotANumber, TransformNotANumber, Projective, Singular, TerrainMesh, MeshBoundsReversed,
        MeshBoundsNotFinite, WorldCornerOverflows, WorldRadiusOverflows, AbsentMeshWithBadRank,
    }

    static FoliageMeshFacts Faulty(MeshHandle mesh) => mesh.Index switch
    {
        20 => new(null, Unusable: true),
        21 => new(new MeshBounds(Vector3.One, Vector3.Zero)),
        22 => new(new MeshBounds(Vector3.Zero, new Vector3(float.NaN))),
        23 => new(new MeshBounds(-Vector3.One, Vector3.One)),
        _ => Meshes(mesh),
    };

    static FoliageInstance Broken(Fault fault)
    {
        var good = new FoliageInstance(new MeshHandle(1), Matrix4x4.Identity, .1f);
        return fault switch
        {
            Fault.RankOne => good with { ThinningRank = 1f },
            Fault.RankNegative => good with { ThinningRank = -.1f },
            Fault.RankNotANumber => good with { ThinningRank = float.NaN },
            Fault.TransformNotANumber => good with { Transform = Matrix4x4.Identity with { M42 = float.NaN } },
            Fault.Projective => good with { Transform = Matrix4x4.Identity with { M14 = .1f } },
            Fault.Singular => good with { Transform = Matrix4x4.CreateScale(1f, 0f, 1f) },
            Fault.TerrainMesh => good with { Mesh = new MeshHandle(20) },
            Fault.MeshBoundsReversed => good with { Mesh = new MeshHandle(21) },
            Fault.MeshBoundsNotFinite => good with { Mesh = new MeshHandle(22) },
            Fault.WorldCornerOverflows => good with { Mesh = new MeshHandle(23), Transform = Matrix4x4.CreateScale(3e38f, 1f, 1f) * Matrix4x4.CreateTranslation(3e38f, 0f, 0f) },
            Fault.WorldRadiusOverflows => good with { Mesh = new MeshHandle(23), Transform = Matrix4x4.CreateScale(2e38f, 1f, 1f) },
            _ => good with { Mesh = new MeshHandle(9), ThinningRank = 2f },
        };
    }

    public static TheoryData<Fault> Faults => new(Enum.GetValues<Fault>());

    [Theory]
    [MemberData(nameof(Faults))]
    public void EachRefusalMatchesTheManagedReference(Fault fault)
    {
        var good = new FoliageInstance(new MeshHandle(1), Matrix4x4.Identity, .1f);
        FoliageInstance[] input = [good, Broken(fault), good];
        var expected = Assert.ThrowsAny<ArgumentException>(() => ManagedFoliageLayoutReference.Build(input, Faulty));

        var actual = Assert.Throws(expected.GetType(), () => FoliagePatchLayout.BuildPacked(input, Faulty, out _));

        Assert.Equal(expected.ParamName, ((ArgumentException)actual).ParamName);
    }

    [Theory]
    [InlineData(Fault.MeshBoundsReversed, Fault.RankOne)]
    [InlineData(Fault.RankOne, Fault.TerrainMesh)]
    [InlineData(Fault.TerrainMesh, Fault.MeshBoundsReversed)]
    public void TheFirstRefusedInstanceInInputOrderNamesTheRefusal(Fault first, Fault second)
    {
        FoliageInstance[] input = [Broken(first), Broken(second)];
        var expected = Assert.Throws<ArgumentException>(() => ManagedFoliageLayoutReference.Build(input, Faulty));

        var actual = Assert.Throws<ArgumentException>(() => FoliagePatchLayout.BuildPacked(input, Faulty, out _));

        Assert.Equal(expected.ParamName, actual.ParamName);
    }

    [Fact]
    public void ASceneRefusesAGroundMeshAsFoliage()
    {
        using var host = new NativeUploadTestScene();
        var material = host.Scene.LoadTileGroundMaterial(4, 4, GroundLayerImages.FlatGroundLayers(4));
        MeshHandle ground = host.Scene.LoadMesh(MeshPrimitives.Box(1f), material);

        var refused = Assert.Throws<ArgumentException>(() =>
            host.Scene.CreateFoliageBatch([new(ground, Matrix4x4.Identity, .1f)]));

        Assert.Equal("handle", refused.ParamName);
    }
}
