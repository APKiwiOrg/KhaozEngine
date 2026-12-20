using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.MetadataOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class RegionOracle
{
    internal const byte NullReference = 5, InvalidOperation = 6;
    internal const string Source = "regions/r_-1_0.json";

    internal sealed class Body
    {
        public int Rx { get; set; }
        public int Rz { get; set; }
        public Layers?[]? Planes { get; set; } = new Layers?[0];
        public Placement?[]? Objects { get; set; } = new Placement?[0];
        public ManifestOracle.Marker?[]? Markers { get; set; } = new ManifestOracle.Marker?[0];
    }

    internal sealed class Layers
    {
        public string? Heights { get; set; }
        public string? Underlay { get; set; }
        public string? Overlay { get; set; }
        public string? OverlayShape { get; set; }
        public string? OverlayRotation { get; set; }
        public string? Settings { get; set; }
    }

    internal sealed class Placement
    {
        public long Id { get; set; }
        public string? ArchetypeId { get; set; } = "";
        public int X { get; set; }
        public int Z { get; set; }
        public int Plane { get; set; }
        public int Rotation { get; set; }
        public string?[]? Tags { get; set; }
    }

    internal static TileRow[] Evaluate(in TileCommand command)
    {
        int size = (int)command.Word(0);
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        var header = JsonSerializer.Deserialize<ManifestOracle.Header>(
            new ReadOnlySpan<byte>(command.Payload, 4, size), options)!;
        var entry = header.Regions![0]!;
        var raw = new ReadOnlySpan<byte>(command.Payload, size + 4, command.Payload.Length - size - 4);
        string actual = Convert.ToHexStringLower(SHA256.HashData(raw));
        if (!string.Equals(actual, entry.Hash, StringComparison.OrdinalIgnoreCase))
            return Refused(5, entry, actualHash: actual, expectedHash: entry.Hash);

        Body? dto;
        try { dto = JsonSerializer.Deserialize<Body>(raw, options); }
        catch (JsonException ex) { return Refused(13, field: ex.Path, cause: 1); }
        if (dto is null) return Refused(12);
        if (dto.Rx != entry.Rx || dto.Rz != entry.Rz)
            return Refused(11, entry, actualRx: dto.Rx, actualRz: dto.Rz);
        if (dto.Planes is null) return Refused(null, untyped: NullReference);
        if (dto.Planes.Length != header.PlaneCount)
            return Refused(6, entry, actualPlanes: dto.Planes.Length, expectedPlanes: header.PlaneCount);

        var rows = new List<TileRow> { I(1, dto.Rx), I(2, dto.Rz), new(3, TileFieldType.U64), Count(4, dto.Planes.Length) };
        for (int i = 0; i < dto.Planes.Length; i++)
        {
            var p = dto.Planes[i];
            rows.Add(new(5, TileFieldType.U8, 63));
            var error = Layer(rows, 6, i, "heights", p?.Heights, 8192)
                ?? Layer(rows, 7, i, "underlay", p?.Underlay, 8192)
                ?? Layer(rows, 8, i, "overlay", p?.Overlay, 8192)
                ?? Layer(rows, 9, i, "overlayShape", p?.OverlayShape, 4096)
                ?? Layer(rows, 10, i, "overlayRotation", p?.OverlayRotation, 4096)
                ?? Layer(rows, 11, i, "settings", p?.Settings, 4096);
            if (error is not null) return error;
        }
        if (dto.Objects is null) return Refused(null, untyped: NullReference);
        rows.Add(new(12, TileFieldType.Bool, 1));
        rows.Add(Count(13, dto.Objects.Length));
        foreach (var obj in dto.Objects)
        {
            if (obj is null) return Refused(null, untyped: NullReference);
            if (!Contains(entry, obj.X, obj.Z, out bool invalidEdge))
                return invalidEdge ? Refused(null, untyped: InvalidOperation) :
                    Refused(7, entry, objectId: obj.Id, archetype: obj.ArchetypeId, x: obj.X, z: obj.Z, tilePlane: obj.Plane);
            if ((uint)obj.Plane >= (uint)header.PlaneCount)
                return Refused(8, entry, objectId: obj.Id, archetype: obj.ArchetypeId, plane: obj.Plane, count: header.PlaneCount);
            rows.Add(new(14, TileFieldType.Bool, 1));
            rows.Add(Long(15, obj.Id));
            rows.Add(S(16, obj.ArchetypeId));
            rows.Add(I(17, obj.X)); rows.Add(I(18, obj.Z)); rows.Add(I(19, obj.Plane)); rows.Add(I(20, obj.Rotation & 3));
            Tags(rows, 21, obj.Tags);
        }
        if (dto.Markers is null) return Refused(null, untyped: NullReference);
        rows.Add(new(23, TileFieldType.Bool, 1));
        rows.Add(Count(24, dto.Markers.Length));
        foreach (var marker in dto.Markers)
        {
            if (marker is null) return Refused(null, untyped: NullReference);
            if (!Contains(entry, marker.X, marker.Z, out bool invalidEdge))
                return invalidEdge ? Refused(null, untyped: InvalidOperation) :
                    Refused(9, entry, marker: marker.Name, x: marker.X, z: marker.Z, tilePlane: marker.Plane);
            if ((uint)marker.Plane >= (uint)header.PlaneCount)
                return Refused(10, entry, marker: marker.Name, plane: marker.Plane, count: header.PlaneCount);
            rows.Add(new(25, TileFieldType.Bool, 1));
            rows.Add(S(26, marker.Name)); rows.Add(I(27, marker.X)); rows.Add(I(28, marker.Z)); rows.Add(I(29, marker.Plane));
            Tags(rows, 30, marker.Tags);
        }
        return rows.ToArray();
    }

    private static bool Contains(ManifestOracle.Region region, int x, int z, out bool invalidEdge)
    {
        int x0 = unchecked(region.Rx * 64), z0 = unchecked(region.Rz * 64);
        long x1 = (long)x0 + 64, z1 = (long)z0 + 64;
        invalidEdge = x1 > int.MaxValue || z1 > int.MaxValue;
        return !invalidEdge && x >= x0 && x < x1 && z >= z0 && z < z1;
    }

    private static TileRow[]? Layer(List<TileRow> rows, uint id, int plane, string name, string? text, int size)
    {
        byte[]? bytes;
        try { bytes = text is null ? null : Convert.FromBase64String(text); }
        catch (FormatException) { return Refused(19, plane: plane, layer: name, cause: 5); }
        if (bytes is not null && bytes.Length != size)
            return Refused(20, plane: plane, layer: name, actualBytes: bytes.Length, expectedBytes: size);
        rows.Add(new(id, TileFieldType.Bytes, Bytes: bytes, Present: bytes is not null));
        return null;
    }

    private static TileRow Count(uint id, int? n) =>
        new(id, TileFieldType.U32, (uint)n.GetValueOrDefault(), Present: n.HasValue);

    private static TileRow Long(uint id, long? n) =>
        new(id, TileFieldType.I64, unchecked((ulong)n.GetValueOrDefault()), Present: n.HasValue);

    private static void Tags(List<TileRow> rows, uint id, string?[]? tags)
    {
        rows.Add(Count(id, tags?.Length));
        if (tags is not null)
            foreach (var tag in tags) rows.Add(S(id + 1, tag));
    }

    internal static TileRow[] Refused(uint? reason, ManifestOracle.Region? region = null, string? field = null,
        string? actualHash = null, string? expectedHash = null, int? actualRx = null, int? actualRz = null,
        int? actualPlanes = null, int? expectedPlanes = null, long? objectId = null, string? archetype = null,
        string? marker = null, int? x = null, int? z = null, int? tilePlane = null, int? plane = null, int? count = null,
        string? layer = null, int? actualBytes = null, int? expectedBytes = null, byte cause = 0, byte untyped = 0)
    {
        var prefix = ManifestOracle.Refused(reason, field, planeCount: count, untyped: untyped);
        prefix[2] = S(103, reason.HasValue ? Source : null);
        var rows = new List<TileRow>();
        foreach (var row in prefix) rows.Add(row);
        rows.Add(new(112, TileFieldType.U8, cause));
        rows.Add(I(150, region?.Rx)); rows.Add(I(151, region?.Rz));
        rows.Add(S(154, actualHash)); rows.Add(S(155, expectedHash));
        rows.Add(I(156, actualRx)); rows.Add(I(157, actualRz));
        rows.Add(I(158, actualPlanes)); rows.Add(I(159, expectedPlanes));
        rows.Add(Long(160, objectId)); rows.Add(S(161, archetype)); rows.Add(S(162, marker));
        rows.Add(I(163, x)); rows.Add(I(164, z)); rows.Add(I(165, tilePlane)); rows.Add(I(166, plane));
        rows.Add(S(167, layer)); rows.Add(I(168, actualBytes)); rows.Add(I(169, expectedBytes));
        return rows.ToArray();
    }
}
