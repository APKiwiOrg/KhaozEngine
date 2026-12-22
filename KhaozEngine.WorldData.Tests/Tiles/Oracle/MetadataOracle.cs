using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class MetadataOracle
{
    internal sealed class Layer
    {
        public string? Id { get; set; } = "";
        public int Plane { get; set; }
        public float OriginX { get; set; }
        public float OriginZ { get; set; }
        public float CellSize { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public byte[]? Density { get; set; } = new byte[0];
        public int Seed { get; set; }
        public float Spacing { get; set; }
        public float ScaleMin { get; set; }
        public float ScaleMax { get; set; }
        public float RootOffset { get; set; }
        public Archetype?[]? Archetypes { get; set; } = new Archetype?[0];
        public ushort[]? AllowedUnderlays { get; set; }
        public bool ExcludeIndoors { get; set; } = true;
        public bool ExcludeSolidObjects { get; set; } = true;
        public float DoorClearance { get; set; }
        public float EdgeFade { get; set; }
    }

    internal sealed class Archetype
    {
        public string? Id { get; set; } = "";
        public float Weight { get; set; }
    }

    internal sealed class Clearance
    {
        public string? MeshRoot { get; set; } = "";
        public float? CellSize { get; set; }
        public string? WaiverTag { get; set; }
        public Rule?[]? Rules { get; set; } = new Rule?[0];
    }

    internal sealed class Rule
    {
        public string? Name { get; set; } = "";
        public string?[]? SubjectTags { get; set; } = new string?[0];
        public string?[]? ObstacleTags { get; set; } = new string?[0];
        public float? Tolerance { get; set; }
    }

    internal static TileRow[] Evaluate(ManifestOracle.Header m)
    {
        if (m.FoliageLayers is { } layers)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (layer is null) return Failure(109, 2, null, I(116, i));
                if (Validate(layer) is { } error) return error;
                if (!ids.Add(layer.Id!)) return Foliage(112, layer.Id);
                if (layer.Plane >= m.PlaneCount)
                    return Failure(113, 2, null, S(115, layer.Id), I(117, layer.Plane), I(118, m.PlaneCount));
            }
        }
        if (m.Clearance is { } settings && Validate(settings) is { } refusal) return refusal;
        if (m.CatalogPaths is null) return ManifestOracle.Refused(field: "collection", untyped: 4);
        if (m.Regions is null) return ManifestOracle.Refused(untyped: 5);
        for (int i = 0; i < m.Regions.Length; i++)
        {
            if (m.Regions[i] is not { } r) return ManifestOracle.Refused(untyped: 5);
            for (int j = 0; j < i; j++)
                if (m.Regions[j]!.Rx == r.Rx && m.Regions[j]!.Rz == r.Rz)
                    return Failure(3, 0, null, I(150, r.Rx), I(151, r.Rz));
        }
        if (m.Markers is null) return ManifestOracle.Refused(untyped: 5);
        var markers = new List<ManifestOracle.Marker>();
        foreach (var marker in m.Markers)
        {
            if (marker is null) return ManifestOracle.Refused(untyped: 5);
            if (marker.Name is null) return ManifestOracle.Refused(field: "key", untyped: 4);
            int index = 0;
            while (index < markers.Count && markers[index].Name != marker.Name) index++;
            if (index == markers.Count) markers.Add(marker);
            else markers[index] = marker;
        }
        m.Markers = markers.ToArray();
        return Success(m);
    }

    private static TileRow[]? Validate(Layer l)
    {
        string? id = l.Id;
        if (l.Archetypes is null) return Foliage(110, id);
        if (l.Density is null) return Failure(114, 4, "density", S(115, id));
        if (string.IsNullOrWhiteSpace(id)) return Foliage(91, id);
        if (l.Plane < 0) return Foliage(92, id, I(117, l.Plane));
        if (!float.IsFinite(l.OriginX) || !float.IsFinite(l.OriginZ))
            return Foliage(93, id, F(119, l.OriginX), F(120, l.OriginZ));
        if (!float.IsFinite(l.CellSize) || l.CellSize <= 0) return Foliage(94, id, F(121, l.CellSize));
        if (l.Width < 1 || l.Height < 1) return Foliage(95, id, I(122, l.Width), I(123, l.Height));
        long samples = (long)l.Width * l.Height;
        if (samples > 16_777_216)
            return Foliage(96, id, new(124, TileFieldType.I64, (ulong)samples), I(125, 16_777_216));
        if (l.Density.Length != samples)
            return Foliage(97, id, I(122, l.Width), I(123, l.Height), I(126, l.Density.Length), I(127, (int)samples),
                new(128, TileFieldType.I64, (ulong)samples));
        if (!float.IsFinite(l.Spacing) || l.Spacing <= 0) return Foliage(98, id, F(129, l.Spacing));
        if (!float.IsFinite(l.ScaleMin) || !float.IsFinite(l.ScaleMax) || l.ScaleMin <= 0 || l.ScaleMax < l.ScaleMin)
            return Foliage(99, id, F(130, l.ScaleMin), F(131, l.ScaleMax));
        if (!float.IsFinite(l.RootOffset)) return Foliage(100, id, F(132, l.RootOffset));
        if (!float.IsFinite(l.DoorClearance) || l.DoorClearance < 0) return Foliage(101, id, F(133, l.DoorClearance));
        if (!float.IsFinite(l.EdgeFade) || l.EdgeFade < 0) return Foliage(102, id, F(134, l.EdgeFade));

        for (int i = 0; i < l.Archetypes.Length; i++)
            if (l.Archetypes[i] is null) return Foliage(111, id, I(137, i));
        if (l.Archetypes.Length == 0) return Foliage(103, id, I(135, 0));
        float total = 0;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < l.Archetypes.Length; i++)
        {
            var a = l.Archetypes[i]!;
            if (string.IsNullOrWhiteSpace(a.Id)) return Foliage(104, id, S(136, a.Id), I(137, i));
            if (!ids.Add(a.Id)) return Foliage(105, id, S(136, a.Id));
            if (!float.IsFinite(a.Weight) || a.Weight <= 0) return Foliage(106, id, S(136, a.Id), F(138, a.Weight));
            total += a.Weight;
        }
        if (!float.IsFinite(total)) return Foliage(107, id, F(139, total));
        ushort[] materials = l.AllowedUnderlays ?? new ushort[0];
        Array.Sort(materials);
        var distinct = new List<ushort>();
        foreach (ushort value in materials)
        {
            if (value == 0) return Foliage(108, id, new TileRow(140, TileFieldType.U16, 0));
            if (distinct.Count == 0 || distinct[distinct.Count - 1] != value) distinct.Add(value);
        }
        l.AllowedUnderlays = distinct.ToArray();
        return null;
    }

    private static TileRow[]? Validate(Clearance c)
    {
        if (c.Rules is null) return Failure(88, 3, "rules");
        for (int i = 0; i < c.Rules.Length; i++)
            if (c.Rules[i] is null) return Failure(83, 3, null, I(146, i));
        string? root = c.MeshRoot;
        if (root is null) return Failure(89, 4, "meshRoot");
        if (root.StartsWith('/') || root.StartsWith('\\') || (root.Length >= 2 && root[1] == ':' && char.IsAsciiLetter(root[0])))
            return Failure(76, 3, null, S(141, root));
        if (root.Contains('\\')) return Failure(77, 3, null, S(141, root));
        float cell = c.CellSize ?? 0.1f;
        if (!(cell >= 0.02f && cell <= 1f))
            return Failure(78, 3, null, F(121, cell), F(142, 0.02f), F(143, 1f));
        if (c.WaiverTag is not null && string.IsNullOrWhiteSpace(c.WaiverTag))
            return Failure(79, 3, null, S(144, c.WaiverTag));
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in c.Rules)
        {
            var r = item!;
            if (string.IsNullOrWhiteSpace(r.Name)) return Failure(84, 3, null, S(145, r.Name));
            float t = r.Tolerance ?? 0;
            if (!(t >= 0) || !float.IsFinite(t)) return Failure(85, 3, null, S(145, r.Name), F(147, t));
            if ((Tags(r.SubjectTags, r.Name, "subjectTags") ?? Tags(r.ObstacleTags, r.Name, "obstacleTags")) is { } error)
                return error;
            if (!names.Add(r.Name)) return Failure(80, 3, null, S(145, r.Name));
        }
        if (c.Rules.Length > 0 && string.IsNullOrWhiteSpace(root))
            return Failure(81, 3, null, S(141, root), I(152, c.Rules.Length));
        return null;
    }

    private static TileRow[]? Tags(string?[]? tags, string rule, string field)
    {
        if (tags is null || tags.Length == 0) return Failure(86, 3, field, S(145, rule), I(148, tags?.Length));
        for (int i = 0; i < tags.Length; i++)
            if (string.IsNullOrWhiteSpace(tags[i])) return Failure(87, 3, field, S(145, rule), I(149, i), S(153, tags[i]));
        return null;
    }

    internal static TileRow I(uint id, int? x) => new(id, TileFieldType.I32, unchecked((uint)x.GetValueOrDefault()), Present: x.HasValue);
    internal static TileRow S(uint id, string? x) => TileRow.String(id, TileFieldType.Utf8, x);
    internal static TileRow F(uint id, float x) => TileRow.Float(id, x);
    private static TileRow Count(uint id, int x) => new(id, TileFieldType.U32, (uint)x);

    private static TileRow[] Foliage(uint reason, string? layer, params TileRow[] detail) =>
        Failure(reason, 2, null, S(115, layer), detail);

    private static TileRow[] Failure(uint reason, byte cause, string? field, TileRow layer, TileRow[] detail)
    {
        var rows = new List<TileRow> { layer };
        foreach (var row in detail) rows.Add(row);
        return Failure(reason, cause, field, rows.ToArray());
    }

    internal static TileRow[] Failure(uint reason, byte cause, string? field, params TileRow[] detail)
    {
        var rows = new List<TileRow>();
        foreach (var row in ManifestOracle.Refused(reason, field)) rows.Add(row);
        rows.Add(new(112, TileFieldType.U8, cause));
        rows.Add(new(113, TileFieldType.U32, reason, Present: cause is 2 or 3));
        rows.Add(S(114, cause == 4 ? field : null));
        foreach (var row in detail)
            if (row.Present) rows.Add(row);
        return rows.ToArray();
    }

    private static TileRow[] Success(ManifestOracle.Header m)
    {
        var rows = new List<TileRow>();
        ManifestOracle.AddHeader(rows, m);
        rows.Add(S(23, m.Schema));
        rows.Add(S(24, "world.json"));
        rows.Add(new(25, TileFieldType.U8, m.FoliageLayers is null ? 1u : 2u));
        if (m.FoliageLayers is { } layers)
        {
            rows.Add(Count(26, layers.Length));
            foreach (var item in layers)
            {
                var l = item!;
                rows.Add(S(27, l.Id)); rows.Add(I(28, l.Plane));
                rows.Add(F(29, l.OriginX)); rows.Add(F(30, l.OriginZ)); rows.Add(F(31, l.CellSize));
                rows.Add(I(32, l.Width)); rows.Add(I(33, l.Height)); rows.Add(new(34, TileFieldType.Bytes, Bytes: l.Density));
                rows.Add(I(35, l.Seed)); rows.Add(F(36, l.Spacing)); rows.Add(F(37, l.ScaleMin)); rows.Add(F(38, l.ScaleMax));
                rows.Add(F(39, l.RootOffset)); rows.Add(Count(40, l.Archetypes!.Length));
                foreach (var a in l.Archetypes) { rows.Add(S(41, a!.Id)); rows.Add(F(42, a.Weight)); }
                rows.Add(Count(43, l.AllowedUnderlays!.Length));
                foreach (ushort value in l.AllowedUnderlays) rows.Add(new(44, TileFieldType.U16, value));
                rows.Add(new(45, TileFieldType.Bool, l.ExcludeIndoors ? 1u : 0u));
                rows.Add(new(46, TileFieldType.Bool, l.ExcludeSolidObjects ? 1u : 0u));
                rows.Add(F(47, l.DoorClearance)); rows.Add(F(48, l.EdgeFade));
            }
        }
        rows.Add(new(49, TileFieldType.U8, m.Clearance is null ? 1u : 2u));
        if (m.Clearance is { } c)
        {
            rows.Add(S(50, c.MeshRoot)); rows.Add(F(51, c.CellSize ?? 0.1f)); rows.Add(S(52, c.WaiverTag));
            rows.Add(Count(53, c.Rules!.Length));
            foreach (var r in c.Rules)
            {
                rows.Add(S(54, r!.Name)); rows.Add(F(55, r.Tolerance ?? 0));
                rows.Add(Count(56, r.SubjectTags!.Length));
                foreach (var tag in r.SubjectTags) rows.Add(S(57, tag));
                rows.Add(Count(58, r.ObstacleTags!.Length));
                foreach (var tag in r.ObstacleTags) rows.Add(S(59, tag));
            }
        }
        return rows.ToArray();
    }
}
