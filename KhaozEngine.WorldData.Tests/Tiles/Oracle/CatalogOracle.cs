using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using static KhaozEngine.Tests.WorldData.Tiles.Oracle.MetadataOracle;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class CatalogOracle
{
    internal const uint First = 6201;
    internal const string A = "catalog-a.json", B = "catalog-b.json";
    internal enum Collision { None, Solid, Wall, WallCorner, Diagonal }
    internal enum Kind { Ground, Water }
    internal enum Tiling { None, Offset, Rotate }

    internal sealed class Body
    {
        public Material[]? Materials { get; set; }
        public Archetype[]? Archetypes { get; set; }
    }

    internal sealed class Material
    {
        public ushort Id { get; set; }
        public string Name { get; set; } = "";
        public string Color { get; set; } = "#ffffff";
        public string? Texture { get; set; }
        public string? NormalTexture { get; set; }
        public string? RoughnessTexture { get; set; }
        public string? HeightTexture { get; set; }
        public float? HeightBlendSharpness { get; set; }
        public Feather? Feather { get; set; }
        public Tiling AntiTiling { get; set; }
        public Kind Kind { get; set; }
        public float? TilesPerMetre { get; set; }
        public Steep? Steep { get; set; }
    }

    internal sealed class Feather
    {
        public float? WidthMetres { get; set; }
        public float? Breakup { get; set; }
    }

    internal sealed class Steep
    {
        public ushort Material { get; set; }
        public float? FromDegrees { get; set; }
        public float? ToDegrees { get; set; }
    }

    internal sealed class Archetype
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string MeshRef { get; set; } = "";
        public string? LodMeshRef { get; set; }
        public int SizeX { get; set; } = 1;
        public int SizeZ { get; set; } = 1;
        public Collision CollisionKind { get; set; }
        public bool IsRoof { get; set; }
        public bool Interactive { get; set; }
        public float YawOffsetDegrees { get; set; }
        public string[]? Tags { get; set; }
        public Surface[]? WalkSurfaces { get; set; }
        public float? CollisionHeight { get; set; }
        public Box[]? CollisionBoxes { get; set; }
    }

    internal sealed class Surface
    {
        public float Height { get; set; }
        public float? MinX { get; set; }
        public float? MaxX { get; set; }
        public float? MinZ { get; set; }
        public float? MaxZ { get; set; }
    }

    internal sealed class Box
    {
        public float MinX { get; set; }
        public float MaxX { get; set; }
        public float MinY { get; set; }
        public float MaxY { get; set; }
        public float MinZ { get; set; }
        public float MaxZ { get; set; }
        public float YawDegrees { get; set; }
    }

    internal static TileRow[] Evaluate(in TileCommand command)
    {
        int length = (int)command.Word(0);
        bool file = command.Payload[4] != 0;
        var first = new Body();
        if (length != 0 && Load(command.Payload, 5, length, A, first) is { } error) return error;
        var second = new Body();
        if (Load(command.Payload, 5 + length, command.Payload.Length - 5 - length, B, second) is { } refused) return refused;
        return Duplicates(first, second, B, A) ?? Rows(first, second, file);
    }

    private static TileRow[]? Load(byte[] payload, int offset, int length, string source, Body body)
    {
        byte[] bytes = new byte[length];
        Array.Copy(payload, offset, bytes, 0, length);
        var schema = CatalogSchemaOracle.Evaluate(new TileCommand(0, TileOpcode.Catalog, bytes));
        if (schema[0].Bits != 0)
        {
            if (schema[2].Present) schema[2] = S(103, source);
            return schema;
        }
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        try
        {
            var data = JsonSerializer.Deserialize<Body>(CatalogSchemaOracle.Decode(bytes), options)!;
            body.Materials = data.Materials;
            body.Archetypes = data.Archetypes;
        }
        catch (JsonException ex) { return CatalogSchemaOracle.Rows(48, source, ex.Path, 1, null, null); }
        if (Duplicates(body, body, source, source) is { } duplicate) return duplicate;
        var materials = body.Materials ?? new Material[0];
        ushort[] ids = new ushort[materials.Length];
        for (int i = 0; i < ids.Length; i++) ids[i] = materials[i].Id;
        Array.Sort(ids);
        foreach (ushort id in ids)
        {
            var m = Find(materials, id)!;
            if (m.Steep is not { } s) continue;
            var companion = Find(materials, s.Material);
            if (s.Material == id || companion is null || companion.Kind == Kind.Water)
                return Failure(s.Material == id ? 60u : companion is null ? 61u : 62u, source, id, m.Name,
                    companion: s.Material, companionName: s.Material == id ? null : companion?.Name);
            float from = s.FromDegrees ?? 40f, to = s.ToDegrees ?? 55f;
            if (!(from > 0 && from < 90))
                return Failure(63, source, id, m.Name, field: "fromDegrees", from: from, to: to);
            if (!(to > 0 && to < 90))
                return Failure(64, source, id, m.Name, field: "toDegrees", from: from, to: to);
            if (!(from < to)) return Failure(65, source, id, m.Name, from: from, to: to,
                defaultFrom: s.FromDegrees is null, defaultTo: s.ToDegrees is null);
            if (!(TileOracleMath.Cos(to * (MathF.PI / 180f)) < TileOracleMath.Cos(from * (MathF.PI / 180f))))
                return Failure(66, source, id, m.Name, from: from, to: to);
        }
        foreach (ushort id in ids)
        {
            var m = Find(materials, id)!;
            if (m.HeightBlendSharpness is { } h)
            {
                if (string.IsNullOrWhiteSpace(m.HeightTexture)) return Failure(141, source, id, m.Name, field: "heightBlendSharpness");
                if (!(h >= 1 && h <= 64)) return Failure(142, source, id, m.Name, field: "heightBlendSharpness", value: h);
            }
            if (m.Feather?.WidthMetres is { } w && (!float.IsFinite(w) || w <= 0))
                return Failure(143, source, id, m.Name, field: "feather.widthMetres", value: w);
            if (m.Feather?.Breakup is { } b && !(b >= 0 && b <= 1))
                return Failure(144, source, id, m.Name, field: "feather.breakup", value: b);
            if ((uint)m.AntiTiling > 2) return Failure(145, source, id, m.Name, field: "antiTiling", value: (int)m.AntiTiling);
        }
        return null;
    }

    private static Material? Find(Material[] materials, ushort id)
    {
        foreach (var m in materials) if (m.Id == id) return m;
        return null;
    }

    private static TileRow[]? Duplicates(Body earlier, Body current, string source, string first)
    {
        bool local = earlier == current;
        foreach (var m in current.Materials ?? new Material[0])
        {
            if (m is null) return NullEntry();
            if (m.Id == 0) return Failure(51, source, m.Id);
            foreach (var old in earlier.Materials ?? new Material[0])
            {
                if (m == old) break;
                if (old.Id == m.Id) return Failure(52, source, m.Id, m.Name, first);
            }
        }
        foreach (var a in current.Archetypes ?? new Archetype[0])
        {
            if (a is null) return NullEntry();
            if (string.IsNullOrWhiteSpace(a.Id)) return Failure(53, source, archetype: a.Id);
            foreach (var old in earlier.Archetypes ?? new Archetype[0])
            {
                if (a == old) break;
                if (old.Id == a.Id) return Failure(54, source, first: first, archetype: a.Id);
            }
            if (!local) continue;
            if (string.IsNullOrWhiteSpace(a.LodMeshRef)) a.LodMeshRef = null;
            if (a.WalkSurfaces is { Length: 0 }) a.WalkSurfaces = null;
            if (a.CollisionBoxes is { Length: 0 }) a.CollisionBoxes = null;
            if (a.WalkSurfaces is { } surfaces)
                for (int i = 0; i < surfaces.Length; i++)
                {
                    if (surfaces[i] is not { } s) return Failure(55, source, archetype: a.Id, surface: i);
                    if (Bounds(source, a.Id, i, false, [s.Height, s.MinX, s.MaxX, s.MinZ, s.MaxZ],
                        ["height", "minX", "maxX", "minZ", "maxZ"]) is { } error) return error;
                }
            if (a.CollisionHeight is { } h && !(float.IsFinite(h) && h > 0))
                return Failure(56, source, archetype: a.Id, field: "collisionHeight", value: h);
            if (a.CollisionBoxes is not { } boxes) continue;
            if (a.CollisionKind is not (Collision.Solid or Collision.Diagonal))
                return Failure(137, source, archetype: a.Id, kind: (int)a.CollisionKind);
            for (int i = 0; i < boxes.Length; i++)
            {
                if (boxes[i] is not { } b) return Failure(138, source, archetype: a.Id, box: i);
                if (Bounds(source, a.Id, i, true, [b.MinX, b.MaxX, b.MinY, b.MaxY, b.MinZ, b.MaxZ, b.YawDegrees],
                    ["minX", "maxX", "minY", "maxY", "minZ", "maxZ", "yawDegrees"]) is { } error) return error;
            }
        }
        return null;
    }

    private static TileRow[]? Bounds(string source, string id, int index, bool box, float?[] values, string[] names)
    {
        int? si = box ? null : index, bi = box ? index : null;
        for (int i = 0; i < values.Length; i++)
            if (values[i] is { } v && !float.IsFinite(v))
                return Failure(box ? 139u : 57u, source, archetype: id, surface: si, box: bi, field: names[i], value: v);
        for (int i = box ? 0 : 1; i + 1 < values.Length; i += 2)
            if (values[i] is { } lo && values[i + 1] is { } hi && !(lo < hi))
                return Failure(box ? 140u : 58u, source, archetype: id, surface: si, box: bi,
                    minField: names[i], maxField: names[i + 1], min: lo, max: hi);
        return null;
    }

    internal static TileRow[] NullEntry() => CatalogSchemaOracle.Rows(null, null, null, 0, null, null, 5);

    internal static TileRow[] Failure(uint reason, string source, ushort? id = null, string? name = null,
        string? first = null, string? archetype = null, int? kind = null, int? surface = null, int? box = null,
        string? field = null, float? value = null, string? minField = null, string? maxField = null, float? min = null,
        float? max = null, ushort? companion = null, string? companionName = null, float? from = null, float? to = null,
        bool? defaultFrom = null, bool? defaultTo = null) =>
    [
        new(101, TileFieldType.U32, 1), new(102, TileFieldType.U32, reason), S(103, source), S(104, field),
        new(112, TileFieldType.U8), S(176, first), U(177, id), S(178, name), S(179, archetype),
        I(180, kind), I(181, surface), I(182, box), Single(183, value), S(184, minField), S(185, maxField),
        Single(186, min), Single(187, max), U(188, companion), S(189, companionName), Single(190, from),
        Single(191, to), Flag(192, defaultFrom), Flag(193, defaultTo),
    ];

    private static TileRow U(uint id, ushort? v) => new(id, TileFieldType.U16, v.GetValueOrDefault(), Present: v.HasValue);
    private static TileRow Flag(uint id, bool? v) => new(id, TileFieldType.Bool, v == true ? 1u : 0u, Present: v.HasValue);
    private static TileRow Single(uint id, float? v) => v.HasValue ? F(id, v.GetValueOrDefault()) : new(id, TileFieldType.F32, Present: false);
    private static TileRow Count(uint id, int n) => new(id, TileFieldType.U32, (uint)n);

    private static void Optional(List<TileRow> rows, uint id, float? value)
    {
        rows.Add(Flag(id, value.HasValue));
        if (value.HasValue) rows.Add(F(id + 1, value.GetValueOrDefault()));
    }

    private static TileRow[] Rows(Body first, Body second, bool file)
    {
        var rows = new List<TileRow>();
        rows.Add(Count(1, (first.Materials?.Length ?? 0) + (second.Materials?.Length ?? 0)));
        foreach (var body in new[] { first, second })
            foreach (var m in body.Materials ?? new Material[0])
            {
                rows.Add(U(2, m.Id)); rows.Add(S(3, body == first ? A : B)); rows.Add(Flag(4, file));
                rows.Add(U(5, m.Id)); rows.Add(S(6, m.Name)); rows.Add(S(7, m.Color)); rows.Add(S(8, m.Texture));
                rows.Add(S(9, m.NormalTexture)); rows.Add(S(10, m.RoughnessTexture)); rows.Add(S(11, m.HeightTexture));
                Optional(rows, 12, m.HeightBlendSharpness); rows.Add(Flag(14, m.Feather is not null));
                if (m.Feather is { } f) { Optional(rows, 15, f.WidthMetres); Optional(rows, 17, f.Breakup); }
                rows.Add(I(19, (int)m.AntiTiling)); rows.Add(I(20, (int)m.Kind)); Optional(rows, 21, m.TilesPerMetre);
                rows.Add(Flag(23, m.Steep is not null));
                if (m.Steep is { } s) { rows.Add(U(24, s.Material)); Optional(rows, 25, s.FromDegrees); Optional(rows, 27, s.ToDegrees); }
            }
        rows.Add(Count(29, (first.Archetypes?.Length ?? 0) + (second.Archetypes?.Length ?? 0)));
        foreach (var body in new[] { first, second })
            foreach (var a in body.Archetypes ?? new Archetype[0])
            {
                rows.Add(S(30, a.Id)); rows.Add(S(31, body == first ? A : B)); rows.Add(Flag(32, file));
                rows.Add(S(33, a.Id)); rows.Add(S(34, a.Name)); rows.Add(S(35, a.MeshRef)); rows.Add(S(36, a.LodMeshRef));
                rows.Add(I(37, a.SizeX)); rows.Add(I(38, a.SizeZ)); rows.Add(I(39, (int)a.CollisionKind));
                rows.Add(Flag(40, a.IsRoof)); rows.Add(Flag(41, a.Interactive)); rows.Add(F(42, a.YawOffsetDegrees));
                rows.Add(new(43, TileFieldType.U32, (uint)(a.Tags?.Length ?? 0), Present: a.Tags is not null));
                if (a.Tags is not null) foreach (var tag in a.Tags) rows.Add(S(44, tag));
                rows.Add(Flag(45, a.WalkSurfaces is not null));
                if (a.WalkSurfaces is { } surfaces)
                {
                    rows.Add(Count(46, surfaces.Length));
                    foreach (var s in surfaces)
                    {
                        rows.Add(Flag(47, true)); rows.Add(F(48, s.Height));
                        Optional(rows, 49, s.MinX); Optional(rows, 51, s.MaxX); Optional(rows, 53, s.MinZ); Optional(rows, 55, s.MaxZ);
                    }
                }
                Optional(rows, 57, a.CollisionHeight);
                rows.Add(Flag(59, a.CollisionBoxes is not null));
                if (a.CollisionBoxes is not { } boxes) continue;
                rows.Add(Count(60, boxes.Length));
                foreach (var b in boxes)
                {
                    rows.Add(Flag(61, true)); rows.Add(F(62, b.MinX)); rows.Add(F(63, b.MaxX)); rows.Add(F(64, b.MinY));
                    rows.Add(F(65, b.MaxY)); rows.Add(F(66, b.MinZ)); rows.Add(F(67, b.MaxZ)); rows.Add(F(68, b.YawDegrees));
                }
            }
        return rows.ToArray();
    }
}
