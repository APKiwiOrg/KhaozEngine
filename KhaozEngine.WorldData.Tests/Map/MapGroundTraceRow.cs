using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Little-endian result words, as the native driver writes them.</summary>
internal sealed class MapGroundWords
{
    private byte[] _bytes = new byte[1 << 16];
    private int _used;

    internal void Add(long value)
    {
        if (_used + 8 > _bytes.Length) Array.Resize(ref _bytes, _bytes.Length * 2);
        BinaryPrimitives.WriteInt64LittleEndian(_bytes.AsSpan(_used), value);
        _used += 8;
    }

    internal void Add(MapExactValue value)
    {
        Add(value.Numerator);
        Add(value.Denominator);
    }

    internal void Add(float value) => Add(BitConverter.SingleToUInt32Bits(value));

    internal void Add(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        while (_used + bytes.Length > _bytes.Length) Array.Resize(ref _bytes, _bytes.Length * 2);
        bytes.CopyTo(_bytes, _used);
        _used += bytes.Length;
    }

    internal void Add(Vector3 value)
    {
        Add(value.X);
        Add(value.Y);
        Add(value.Z);
    }

    internal void Add(MapFallbackCell cell)
    {
        Add(cell.SlotCell);
        Add(cell.Sw);
        Add(cell.Se);
        Add(cell.Nw);
        Add(cell.Ne);
    }

    internal void Clear() => _used = 0;
    internal string Digest() => Convert.ToHexStringLower(SHA256.HashData(_bytes.AsSpan(0, _used)));
}

/// <summary>Collects the digests of one group and counts its kinds: refusal numbers, or places for points.</summary>
internal sealed class MapGroundGroup
{
    private readonly StringBuilder _digests = new();
    private readonly SortedDictionary<int, int> _kinds = [];
    internal int Count { get; private set; }

    internal void Add(string digest, MapDocumentRefusal? refusal = null)
    {
        Count++;
        _digests.Append(digest).Append('\n');
        if (refusal is { } reason) Tally((int)reason);
    }

    internal void Tally(int kind) => _kinds[kind] = _kinds.GetValueOrDefault(kind) + 1;

    internal string Row(string name, long items)
    {
        var counts = new List<string>();
        foreach (var (kind, count) in _kinds) counts.Add(string.Create(CultureInfo.InvariantCulture, $"{kind}:{count}"));
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(_digests.ToString())));
        return string.Create(CultureInfo.InvariantCulture,
            $"{name}\t{Count}\t{items}\t{(counts.Count == 0 ? "-" : string.Join(',', counts))}\t{digest}");
    }
}

internal sealed record MapGroundShape(MapGroundCase Input, MapSurfaceRef Surface, MapSurfacePatch Patch,
    MapCompiledPatch? Compiled, MapDocumentException? Refusal);

internal static class MapGroundTraceRow
{
    internal static MapGroundShape Compile(MapGroundCase input)
    {
        MapSurfacePatch patch = MapSurfacePatchCodec.Decode(input.Wire(), input.Key);
        MapSurfaceRef surface = input.Surface;
        try
        {
            var validated = new MapValidatedSurfacePatch(surface, patch);
            MapCompiledPatch compiled = MapSurfaceCompiler.Compile(validated, input.CellMask, input.MaxFaces, input.Logical);
            return new(input, surface, patch, compiled, null);
        }
        catch (MapDocumentException error) { return new(input, surface, patch, null, error); }
    }

    /// <summary>Writes the shape and the counts that go with it. Returns the number of faces.</summary>
    internal static int Write(MapGroundShape shape, MapGroundWords words)
    {
        MapCompiledPatch compiled = shape.Compiled!;
        words.Add(compiled.Anchor.X);
        words.Add(compiled.Anchor.Y);
        words.Add(compiled.Anchor.Z);
        words.Add((long)compiled.Role);
        words.Add(compiled.Faces.Count);
        words.Add(compiled.VertexIds.Count);
        words.Add(compiled.LegacyFallbackCells.Count);
        for (int i = 0; i < compiled.VertexIds.Count; i++)
        {
            MapLatticeAddress address = compiled.VertexIds[i].Address;
            if (compiled.VertexIds[i].SurfaceId != shape.Surface.Id) throw new InvalidOperationException("vertex owner");
            words.Add(address.X);
            words.Add(address.Z);
            words.Add(address.Denominator);
            words.Add(compiled.ExactVertices[i].X);
            words.Add(compiled.ExactVertices[i].Y);
            words.Add(compiled.ExactVertices[i].Z);
            words.Add(compiled.Offsets[i]);
        }

        for (int i = 0; i < compiled.Faces.Count; i++)
        {
            MapCompiledFace face = compiled.Faces[i];
            MapPaintCoverage paint = compiled.Paint[i];
            if (face.Key.OwnerId != shape.Surface.Id || face.Key.Patch != compiled.Key || face.Key.Side != MapSide.Front ||
                paint.Face != face.Key)
                throw new InvalidOperationException("face key");
            words.Add(face.Key.Primitive);
            words.Add(face.Key.ParentTriangle);
            words.Add(face.Key.Child);
            words.Add((long)face.Role);
            words.Add(face.A);
            words.Add(face.B);
            words.Add(face.C);
            words.Add(face.Normal);
            words.Add(paint.Underlay);
            words.Add(paint.Overlay);
            words.Add(paint.OverlayCovers ? 1 : 0);
            words.Add(paint.Feather ? 1 : 0);
        }

        foreach (MapFallbackCell cell in compiled.LegacyFallbackCells) words.Add(cell);
        WriteCounts(shape, words);
        return compiled.Faces.Count;
    }

    private static void WriteCounts(MapGroundShape shape, MapGroundWords words)
    {
        var validated = new MapValidatedSurfacePatch(shape.Surface, shape.Patch);
        words.Add(MapSurfaceCompiler.CountFaces(validated, shape.Input.CellMask, logical: false));
        words.Add(MapSurfaceCompiler.CountFaces(validated, MapSlotCellMask.All, logical: true));
        for (int z = 0; z < shape.Patch.Depth; z++)
        {
            int x = z * 7 % shape.Patch.Width;
            int cell = (shape.Patch.CellMinZ + z) * 64 + shape.Patch.CellMinX + x;
            words.Add(MapSurfaceCompiler.CountFaces(shape.Surface, shape.Patch, cell));
        }

        IReadOnlyList<MapFallbackCell> fallback = MapSurfaceCompiler.FallbackCells(validated, shape.Input.CellMask);
        words.Add(fallback.Count);
        foreach (MapFallbackCell cell in fallback) words.Add(cell);
    }

    /// <summary>The reply to one case, readable, with the digest of the shape.</summary>
    internal static string Evaluate(MapGroundCase input, MapGroundWords words)
    {
        MapGroundShape shape = Compile(input);
        if (shape.Refusal is { } refusal) return Refused(refusal);
        words.Clear();
        int faces = Write(shape, words);
        MapCompiledPatch compiled = shape.Compiled!;
        return string.Create(CultureInfo.InvariantCulture,
            $"ok|faces={faces}|vertices={compiled.VertexIds.Count}|fallback={compiled.LegacyFallbackCells.Count}|anchor={compiled.Anchor.X},{compiled.Anchor.Y},{compiled.Anchor.Z}|{words.Digest()}");
    }

    /// <summary>The identifiers in the order of the native field list.</summary>
    internal static string Refused(MapDocumentException error, bool placed = false)
    {
        var row = new StringBuilder("refused|").Append((int)error.Reason!.Value);
        void Text(string field, string? value)
        {
            if (value is not null) row.Append('|').Append(field).Append('=').Append(Hex(value));
        }
        void Integer(string field, long? value)
        {
            if (value is long n) row.Append('|').Append(field).Append('=').Append(n.ToString(CultureInfo.InvariantCulture));
        }
        if (error.Operation == "Freeze")
        {
            if (error.ActualNumber is { } actual) Integer("actual_number", BitConverter.DoubleToInt64Bits(actual));
            if (error.MinimumNumber is { } minimum) Integer("minimum_number", BitConverter.DoubleToInt64Bits(minimum));
            Text("operation", error.Operation);
            if (error.MaximumNumber is { } maximum) Integer("maximum_number", BitConverter.DoubleToInt64Bits(maximum));
            return row.ToString();
        }
        if (error.Patch is { } key)
            row.Append(CultureInfo.InvariantCulture, $"|patch={Hex(key.SurfaceId)},{key.SlotX},{key.SlotZ}");
        Text("field_path", error.FieldPath);
        Text("budget", error.Budget);
        Text("record_id", error.RecordId);
        Text("record_type", error.RecordType?.Name);
        Text("enum_type", error.EnumType?.Name);
        Integer("actual_count", error.ActualCount);
        Integer("actual_integer", error.ActualInteger);
        Integer("minimum_integer", error.MinimumInteger);
        Integer("maximum_integer", error.MaximumInteger);
        Integer("limit", error.Limit);
        if (placed) Integer("index", error.Index);
        Integer("resolution_status", (int?)error.ResolutionStatus);
        Text("surface_id", error.SurfaceId);
        if (placed) Text("subject_kind", error.SubjectKind);
        Text("operation", error.Operation);
        Integer("slot_cell", error.SlotCell);
        if (error.Address is { } address)
            row.Append(CultureInfo.InvariantCulture, $"|address={address.X},{address.Z},{address.Denominator}");
        if (error.MinimumNumber is { } least) Integer("minimum_number", BitConverter.DoubleToInt64Bits(least));
        if (error.MaximumNumber is { } most) Integer("maximum_number", BitConverter.DoubleToInt64Bits(most));
        return row.ToString();
    }

    private static string Hex(string text) => Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text));
}
