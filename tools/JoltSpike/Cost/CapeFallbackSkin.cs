using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using KhaozEngine.Attachments;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed class CapeFallbackSkin
{
    private readonly Vector3[] _positions;
    private readonly Matrix4x4[] _inverseBind;
    private readonly Influence[] _influences;
    private readonly int[] _motionOrdinal;

    private CapeFallbackSkin(Vector3[] positions, Matrix4x4[] inverseBind, Influence[] influences, int[] motionOrdinal)
    {
        _positions = positions;
        _inverseBind = inverseBind;
        _influences = influences;
        _motionOrdinal = motionOrdinal;
        if (!Matrix4x4.Invert(inverseBind[0], out Matrix4x4 chest) ||
            !Matrix4x4.Invert(inverseBind[1], out Matrix4x4 support))
            throw new InvalidDataException("A frozen host bind matrix is singular.");
        ChestBind = chest;
        SupportBind = support;
    }

    internal Matrix4x4 ChestBind { get; }
    internal Matrix4x4 SupportBind { get; }
    internal int VertexCount => _positions.Length;

    internal static CapeFallbackSkin Read(ClothSurface surface, IReadOnlyList<string> jointNames)
    {
        byte[] glb = surface.Mesh;
        int jsonSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12)));
        using var json = JsonDocument.Parse(glb.AsMemory(20, jsonSize));
        JsonElement model = json.RootElement;
        var skin = model.GetProperty("skins")[0];
        var attrs = model.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes");
        var positionView = View(attrs.GetProperty("POSITION").GetInt32(), 5126, "VEC3", 12);
        var jointView = View(attrs.GetProperty("JOINTS_0").GetInt32(), 5121, "VEC4", 4);
        var weightView = View(attrs.GetProperty("WEIGHTS_0").GetInt32(), 5126, "VEC4", 16);
        var bindView = View(skin.GetProperty("inverseBindMatrices").GetInt32(), 5126, "MAT4", 64);
        var jointNodes = skin.GetProperty("joints");
        if (surface.Source.Length != positionView.Count || jointView.Count != positionView.Count ||
            weightView.Count != positionView.Count || bindView.Count != jointNodes.GetArrayLength())
            throw new InvalidDataException("The archived cape binding does not match the fitted surface.");

        var byName = jointNames.Select((name, index) => (name, index))
            .ToDictionary(row => row.name, row => row.index, StringComparer.Ordinal);
        var inverse = new Matrix4x4[bindView.Count];
        var ordinals = new int[bindView.Count];
        for (int i = 0; i < inverse.Length; i++)
        {
            string name = model.GetProperty("nodes")[jointNodes[i].GetInt32()].GetProperty("name").GetString()!;
            ordinals[i] = name switch { "hip" => -2, "knee" => -1, _ => byName[name] };
            int start = bindView.Start + i * bindView.Stride;
            inverse[i] = new(Read(0), Read(1), Read(2), Read(3), Read(4), Read(5), Read(6), Read(7),
                Read(8), Read(9), Read(10), Read(11), Read(12), Read(13), Read(14), Read(15));

            float Read(int ordinal) => BinaryPrimitives.ReadSingleLittleEndian(glb.AsSpan(start + 4 * ordinal));
        }
        if (ordinals[0] != -2 || ordinals[1] != -1 || byName.Count + 2 != ordinals.Length ||
            ordinals.Distinct().Count() != ordinals.Length)
            throw new InvalidDataException("The archived cape does not bind the same motion joints.");

        var influences = new Influence[surface.Source.Length];
        for (int i = 0; i < influences.Length; i++)
        {
            int joints = jointView.Start + i * jointView.Stride;
            int weights = weightView.Start + i * weightView.Stride;
            var row = new Influence(glb[joints], glb[joints + 1], glb[joints + 2], glb[joints + 3],
                new(ReadWeight(0), ReadWeight(1), ReadWeight(2), ReadWeight(3)));
            if (Math.Max(Math.Max(row.A, row.B), Math.Max(row.C, row.D)) >= inverse.Length ||
                !float.IsFinite(row.Weight.LengthSquared()))
                throw new InvalidDataException("The frozen fallback weights do not index the cape palette.");
            influences[i] = row;

            float ReadWeight(int ordinal) => BinaryPrimitives.ReadSingleLittleEndian(glb.AsSpan(weights + 4 * ordinal));
        }

        return new(surface.Source, inverse, influences, ordinals);

        Accessor View(int index, int component, string type, int bytes)
        {
            var accessor = model.GetProperty("accessors")[index];
            var buffer = model.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
            if (accessor.GetProperty("componentType").GetInt32() != component ||
                accessor.GetProperty("type").GetString() != type || buffer.GetProperty("buffer").GetInt32() != 0)
                throw new InvalidDataException("The frozen cape uses an unsupported skin accessor.");
            int stride = buffer.TryGetProperty("byteStride", out var step) ? step.GetInt32() : bytes;
            return new(28 + jsonSize + Offset(buffer) + Offset(accessor), stride, accessor.GetProperty("count").GetInt32());
        }

        static int Offset(JsonElement item) => item.TryGetProperty("byteOffset", out var offset) ? offset.GetInt32() : 0;
    }

    internal Matrix4x4[] CreatePalette() => new Matrix4x4[_inverseBind.Length];

    internal void Skin(in Matrix4x4 chest, in Matrix4x4 support, ReadOnlySpan<Matrix4x4> guides,
        Span<Matrix4x4> palette, Span<Vector3> output)
    {
        using var phase = ClothPhaseTrace.Enter(ClothPhase.Surface);
        for (int bone = 0; bone < palette.Length; bone++)
        {
            int ordinal = _motionOrdinal[bone];
            var pose = ordinal switch { -2 => chest, -1 => support, _ => guides[ordinal] };
            palette[bone] = _inverseBind[bone] * pose;
        }
        for (int i = 0; i < output.Length; i++)
        {
            var row = _influences[i];
            Vector3 position = _positions[i];
            output[i] = row.Weight.X * Vector3.Transform(position, palette[row.A]) +
                        row.Weight.Y * Vector3.Transform(position, palette[row.B]) +
                        row.Weight.Z * Vector3.Transform(position, palette[row.C]) +
                        row.Weight.W * Vector3.Transform(position, palette[row.D]);
        }
    }

    private readonly record struct Accessor(int Start, int Stride, int Count);
    private readonly record struct Influence(byte A, byte B, byte C, byte D, Vector4 Weight);
}

internal sealed record CapeFallback(ChainRig Rig, CapeFallbackSkin Skin);
