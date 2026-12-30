using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.Terrain;

/// <summary>The native prop merge against its reference without fused sums, as raw vertex, index and outline values
/// with the facts that publishing them needs.</summary>
public sealed class PropClusterNativeParityTests
{
    [Theory]
    [InlineData("kit", 0f)]
    [InlineData("kit", 0.4f)]
    [InlineData("kit", 1.5f)]
    [InlineData("kit", 6f)]
    [InlineData("malformed", 0f)]
    [InlineData("malformed", 0.5f)]
    // More than 65,535 vertices, kept and thinned, so both have wide indices and the thinned one is asked for twice.
    [InlineData("large", 0f)]
    [InlineData("large", 0.01f)]
    [InlineData("large", 2f)]
    // The last vertex that a narrow index names, and the first one that it does not.
    [InlineData("border", 0f)]
    [InlineData("past the border", 0f)]
    [InlineData("unknown", 0f)]
    [InlineData("unknown", 1.5f)]
    [InlineData("nothing", 1.5f)]
    [InlineData("far", 1e-6f)]
    [InlineData("far", 1.5f)]
    public void The_native_mesh_and_its_upload_are_the_reference_ones_bit_for_bit(string cluster, float cell)
    {
        (List<PropPlacement> placements, Dictionary<string, GltfMesh?> sources) = Cluster(cluster);
        GltfMesh expected = PropClusterReference.Build(placements, sources, cell, out long expectedDropped);

        PropClusterMesh actual = PropClusterNative.Build(placements, sources!, cell, out long dropped);

        Assert.Equal(expectedDropped, dropped);
        PreparedMeshUpload upload = actual.Upload;
        AssertSame(expected.Vertices, upload.Streams.Vertices);
        AssertSame(OutlineNormalBuilder.Build(expected.Vertices, expected.Indices32), upload.Streams.OutlineNormals);
        if (expected.IndexFormat == GpuIndexFormat.UInt16) Assert.Equal(expected.Indices, upload.Indices16);
        else
        {
            Assert.Null(upload.Indices16);
            Assert.Equal(expected.Indices32, upload.Streams.Indices);
        }
        AssertSame(SceneUploadPublication.From(expected), upload.Publication);
        Assert.Equal(CoverageUploadEvidence.Hash(Array.ConvertAll(expected.Vertices, vertex => vertex.Position), expected.Indices32),
            upload.Publication.Coverage.Fingerprint);

        Assert.Same(actual.Mesh, actual.Mesh);
        AssertSame(expected.Vertices, actual.Mesh.Vertices);
        Assert.Equal(expected.Indices32, actual.Mesh.Indices32);
        Assert.Equal(expected.IndexFormat, actual.Mesh.IndexFormat);
    }

    // PropHlod fuses its sums where the processor can. With u the largest relative error of one rounding, a placed
    // coordinate has at most three roundings on each side, so the two differ by at most 6u of its summed magnitudes.
    // A turned unit normal is off by at most 12u on each side: 3u from the turn, 8.5u from the length and quotient.
    // Every cell here holds the three equal vertices of one box corner. Their mean adds at most four roundings on each
    // side, and the mean normal is at least 0.57 long, so normalising it leaves less than 128u.
    [Theory]
    [InlineData(0f)]
    [InlineData(0.7f)]
    public void The_native_mesh_is_that_of_PropHlod_but_for_the_roundings_of_fused_sums(float cell)
    {
        const float u = 1f / (1 << 24);
        var placements = new List<PropPlacement>
        {
            new("box", 11.13f, 2.21f, 7.47f, 2.1f, 0.4f, 0),
            new("box", 17.36f, 1.87f, 9.92f, 2.6f, -1.9f, 0),
            new("box", 12.71f, 0.34f, 15.18f, 3.3f, 2.7f, 0),
        };
        var sources = new Dictionary<string, GltfMesh?> { ["box"] = MeshPrimitives.Box(1f) };
        // A placed corner is within its scale of the placement, so its summed magnitudes stay below 32.
        const float placed = 6f * u * 32f;
        const float averaged = placed + 8f * u * 32f;
        // One rounding can put a vertex on a cell border into the next cell, so no vertex here is near one.
        GltfMesh merged = PropClusterReference.Merge(placements, sources, out _);
        if (cell > 0f)
            Assert.All(merged.Vertices, vertex =>
            {
                Assert.True(ToBorder(vertex.Position.X, cell) > 100f * averaged);
                Assert.True(ToBorder(vertex.Position.Y, cell) > 100f * averaged);
                Assert.True(ToBorder(vertex.Position.Z, cell) > 100f * averaged);
            });

        GltfMesh expected = PropHlod.BuildMergedMesh(placements, sources!, cell);
        GltfMesh actual = PropClusterNative.Build(placements, sources!, cell, out _).Mesh;

        Assert.Equal(expected.Indices32, actual.Indices32);
        Assert.Equal(cell > 0f ? 24 : 72, actual.Vertices.Length);
        for (int i = 0; i < expected.Vertices.Length; i++)
        {
            AssertWithin(expected.Vertices[i].Position, actual.Vertices[i].Position, cell > 0f ? averaged : placed);
            AssertWithin(expected.Vertices[i].Normal, actual.Vertices[i].Normal, cell > 0f ? 128f * u : 24f * u);
            Assert.Equal(expected.Vertices[i].Color, actual.Vertices[i].Color);
            Assert.Equal(expected.Vertices[i].Uv, actual.Vertices[i].Uv);
            Assert.Equal(expected.Vertices[i].Tangent, actual.Vertices[i].Tangent);
        }
    }

    static float ToBorder(float position, float cell)
    {
        float cells = position / cell;
        return MathF.Abs(cells - MathF.Round(cells)) * cell;
    }

    static (List<PropPlacement> Placements, Dictionary<string, GltfMesh?> Sources) Cluster(string name)
    {
        GltfMesh crown = Painted(MeshPrimitives.Sphere(1.4f, rings: 9, segments: 13), 0.2f);
        GltfMesh trunk = Painted(MeshPrimitives.Box(0.8f), 0.7f);
        var sources = new Dictionary<string, GltfMesh?>
        {
            // A model of two parts, one of one part, and a small one.
            ["tree"] = Joined(crown, trunk),
            ["rock"] = Painted(MeshPrimitives.Sphere(0.9f, rings: 6, segments: 8), 0.4f),
            ["crate"] = Painted(MeshPrimitives.Box(0.6f), 0.9f),
        };
        switch (name)
        {
            case "kit":
                return (Spread(60, "tree", "rock", "crate", "missing"), sources);
            case "malformed":
                // Corners past the end, and lists that do not end on a triangle, so the next prop finishes it.
                sources["tree"] = new GltfMesh(crown.Vertices, [.. crown.Indices32, 1u, 2u, (uint)crown.Vertices.Length, uint.MaxValue]);
                sources["rock"] = new GltfMesh(trunk.Vertices, [0u, 1u, 2u, 900u, 3u]);
                sources["crate"] = new GltfMesh([], [0u, 1u, 2u]);
                sources["null"] = null;
                return (Spread(24, "tree", "rock", "crate", "null"), sources);
            case "large":
                sources["tree"] = Painted(MeshPrimitives.Sphere(1.4f, rings: 40, segments: 60), 0.3f);
                return (Spread(30, "tree"), sources);
            case "border":
                sources["tree"] = Reaching(65_536);
                return (Spread(1, "tree"), sources);
            case "past the border":
                sources["tree"] = Reaching(65_537);
                return (Spread(1, "tree"), sources);
            case "unknown":
                return (Spread(3, "missing"), sources);
            case "nothing":
                return ([], sources);
            case "far":
                List<PropPlacement> props = Spread(6, "tree", "rock");
                props.Add(new PropPlacement("rock", float.MaxValue, 0f, float.MinValue, 1f, 0.3f, 0));
                props.Add(new PropPlacement("rock", 1f, float.NaN, 2f, 1f, 0.6f, 0));
                props.Add(new PropPlacement("rock", 1f, 2f, 3f, float.MaxValue, 0.9f, 0));
                return (props, sources);
            default:
                throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    static List<PropPlacement> Spread(int count, params string[] ids)
    {
        var placements = new List<PropPlacement>();
        for (int i = 0; i < count; i++)
            placements.Add(new PropPlacement(ids[i % ids.Length], i * 7 % 40 + 0.37f * i, 3f + 0.05f * i,
                i * 13 % 40 - 0.21f * i, 0.8f + 0.03f * i, 1.7f * i - 9f, i));
        return placements;
    }

    // Colour, texture coordinate and tangent differ from vertex to vertex, so a lane that is lost or kept shows.
    static GltfMesh Painted(GltfMesh mesh, float tint)
    {
        ModelVertex[] vertices = mesh.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i].Color = new Vector4(tint, i % 7 / 7f, i % 11 / 11f, 1f);
            vertices[i].Uv = new Vector2(i * 0.13f, tint - i * 0.07f);
            vertices[i].Tangent = new Vector4(1f, 0f, 0f, -1f);
        }
        return new GltfMesh(vertices, mesh.Indices32.ToArray());
    }

    static GltfMesh Reaching(int vertexCount)
    {
        GltfMesh box = Painted(MeshPrimitives.Box(0.8f), 0.7f);
        var vertices = new ModelVertex[vertexCount];
        for (int i = 0; i < vertexCount; i++) vertices[i] = box.Vertices[i % box.Vertices.Length];
        return new GltfMesh(vertices, [.. box.Indices32, 0u, 1u, (uint)vertexCount - 1u]);
    }

    static GltfMesh Joined(GltfMesh first, GltfMesh second) => new([.. first.Vertices, .. second.Vertices],
        [.. first.Indices32, .. second.Indices32.Select(index => index + (uint)first.Vertices.Length)]);

    static void AssertSame(in SceneUploadPublication expected, in SceneUploadPublication actual)
    {
        Assert.Equal(expected.IndexCount, actual.IndexCount);
        Assert.Equal(expected.IndexFormat, actual.IndexFormat);
        Assert.Equal(expected.OpaqueFoliage, actual.OpaqueFoliage);
        Assert.Equal(expected.Coverage.FinitePositionSinkInputs, actual.Coverage.FinitePositionSinkInputs);
        foreach ((MeshBounds want, MeshBounds got) in new[]
            { (expected.Bounds, actual.Bounds), (expected.Coverage.Bounds, actual.Coverage.Bounds) })
        {
            AssertSame([want.Min, want.Max, want.Center], [got.Min, got.Max, got.Center]);
            Assert.Equal(want.Radius, got.Radius);
        }
        Assert.Equal((0f, false, null), (actual.AlphaCutoff, actual.Ground, actual.Sampler));
    }

    // Raw words, with every NaN as one value because its payload depends on the processor.
    static void AssertSame<T>(T[] expected, T[] actual) where T : unmanaged =>
        Assert.Equal(Words(expected), Words(actual));

    static int[] Words<T>(T[] values) where T : unmanaged
    {
        float[] lanes = MemoryMarshal.Cast<T, float>(values.AsSpan()).ToArray();
        return Array.ConvertAll(lanes, lane => float.IsNaN(lane) ? int.MinValue + 1 : BitConverter.SingleToInt32Bits(lane));
    }

    static void AssertWithin(Vector3 expected, Vector3 actual, float bound)
    {
        Assert.InRange(actual.X, expected.X - bound, expected.X + bound);
        Assert.InRange(actual.Y, expected.Y - bound, expected.Y + bound);
        Assert.InRange(actual.Z, expected.Z - bound, expected.Z + bound);
    }
}
