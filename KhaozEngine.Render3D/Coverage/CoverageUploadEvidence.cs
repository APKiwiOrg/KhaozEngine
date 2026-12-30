using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace KhaozEngine.Render3D;

// Cold geometry authentication. Asset-byte authentication remains the caller's separate responsibility.
internal sealed class CoverageUploadEvidence
{
    // Conservative owned metadata allowance for the witness, digest string and generation-keyed index entry.
    internal const long RetainedCpuBytes = 384;
    internal readonly string Fingerprint;
    internal readonly MeshBounds Bounds;
    internal readonly bool FinitePositionSinkInputs;

    internal CoverageUploadEvidence(GltfMesh mesh) : this(Hash(mesh.Vertices, mesh.Indices32),
        MeshBounds.FromVertices(mesh.Vertices), HasFinitePositionSinkInputs(mesh.Vertices))
    {
    }

    internal CoverageUploadEvidence(string fingerprint, in MeshBounds bounds, bool finitePositionSinkInputs)
    {
        Fingerprint = fingerprint;
        Bounds = bounds;
        FinitePositionSinkInputs = finitePositionSinkInputs;
    }

    static bool HasFinitePositionSinkInputs(ReadOnlySpan<ModelVertex> vertices)
    {
        foreach (ref readonly ModelVertex v in vertices)
            if (!float.IsFinite(v.Normal.X) || !float.IsFinite(v.Color.X)
                || !float.IsFinite(v.Uv.X) || !float.IsFinite(v.Tangent.X)) return false;
        return true;
    }

    internal static string Hash(Vector3[] positions, uint[] indices)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(positions.Length));
        hash.AppendData(MemoryMarshal.AsBytes(positions.AsSpan()));
        hash.AppendData(BitConverter.GetBytes(indices.Length));
        hash.AppendData(MemoryMarshal.AsBytes(indices.AsSpan()));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The hash of the positions and indices, read in blocks so that a large mesh is not copied.</summary>
    internal static string Hash(ReadOnlySpan<ModelVertex> vertices, ReadOnlySpan<uint> indices)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendPositions(hash, vertices);
        hash.AppendData(BitConverter.GetBytes(indices.Length));
        hash.AppendData(MemoryMarshal.AsBytes(indices));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The same hash as that of the widened indices.</summary>
    internal static string Hash(ReadOnlySpan<ModelVertex> vertices, ReadOnlySpan<ushort> indices)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendPositions(hash, vertices);
        hash.AppendData(BitConverter.GetBytes(indices.Length));
        Span<uint> block = stackalloc uint[Block];
        for (int start = 0; start < indices.Length; start += Block)
        {
            ReadOnlySpan<ushort> part = indices[start..Math.Min(start + Block, indices.Length)];
            for (int i = 0; i < part.Length; i++) block[i] = part[i];
            hash.AppendData(MemoryMarshal.AsBytes(block[..part.Length]));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    const int Block = 512;

    static void AppendPositions(IncrementalHash hash, ReadOnlySpan<ModelVertex> vertices)
    {
        hash.AppendData(BitConverter.GetBytes(vertices.Length));
        Span<Vector3> block = stackalloc Vector3[Block];
        for (int start = 0; start < vertices.Length; start += Block)
        {
            ReadOnlySpan<ModelVertex> part = vertices[start..Math.Min(start + Block, vertices.Length)];
            for (int i = 0; i < part.Length; i++) block[i] = part[i].Position;
            hash.AppendData(MemoryMarshal.AsBytes(block[..part.Length]));
        }
    }
}

internal sealed class CoverageRigidSourceEvidence
{
    readonly Dictionary<int, string> slices = new();
    internal IReadOnlyDictionary<int, string> Slices { get; }
    internal readonly MeshBounds Bounds;
    internal readonly bool Supported;

    internal CoverageRigidSourceEvidence(CoverageSourceTopology source)
    {
        Slices = new System.Collections.ObjectModel.ReadOnlyDictionary<int, string>(slices);
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (Vector3 p in source.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        Bounds = new(min, max);
        foreach (int slice in source.Materials.Select(m => m.Slice))
        {
            var vertices = source.Vertices.Select((v, i) => (v, i)).Where(v => v.v.MaterialSlice == slice).ToArray();
            if (vertices.Length == 0 || vertices.Any(v => v.v.SliceVertex >= vertices.Length)) return;
            var positions = new Vector3[vertices.Max(v => v.v.SliceVertex) + 1];
            var seen = new bool[positions.Length];
            foreach (var (v, i) in vertices)
            {
                if (seen[v.SliceVertex] && positions[v.SliceVertex] != source.Positions[i]) return;
                seen[v.SliceVertex] = true;
                positions[v.SliceVertex] = source.Positions[i];
            }
            if (seen.Any(value => !value)) return;
            uint[] indices = source.Triangles.Where(t => t.MaterialSlice == slice).SelectMany(t =>
                new[] { (uint)source.Vertices[t.A].SliceVertex, (uint)source.Vertices[t.B].SliceVertex,
                    (uint)source.Vertices[t.C].SliceVertex }).ToArray();
            slices.Add(slice, CoverageUploadEvidence.Hash(positions, indices));
        }
        Supported = source.Materials.All(m => m.AlphaMode == 0) && Slices.Count > 0;
    }
}
