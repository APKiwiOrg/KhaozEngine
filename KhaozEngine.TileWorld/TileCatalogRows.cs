using System;
using System.Collections.Generic;
using System.IO;
using Reader = KhaozEngine.TileWorld.TileManifestRows.Reader;
using Writer = KhaozEngine.TileWorld.TileManifestRows.Writer;

namespace KhaozEngine.TileWorld;

internal sealed record TileCatalogRows(TileCatalogRows.Material[] Materials, TileCatalogRows.Archetype[] Archetypes)
{
    internal sealed record Material(ushort Key, string SourceName, bool IsFile, GroundMaterial Value);
    internal sealed record Archetype(string Key, string SourceName, bool IsFile, TileObjectArchetype Value);

    internal static TileCatalogRows? Stage(TileWorldCatalogs catalog)
    {
        var materials = new Material[catalog.MaterialCount];
        var archetypes = new Archetype[catalog.ArchetypeCount];
        int index = 0;
        var m = catalog.MaterialEntries();
        while (m.MoveNext())
        {
            var (key, value) = m.Current;
            var (name, file) = catalog.MaterialOrigin(key);
            if (name is null || value is null) return null;
            materials[index++] = new(key, name, file, value);
        }
        index = 0;
        var a = catalog.ArchetypeEntries();
        while (a.MoveNext())
        {
            var (key, value) = a.Current;
            var (name, file) = catalog.ArchetypeOrigin(key);
            if (name is null || value is null) return null;
            archetypes[index++] = new(key, name, file, value);
        }
        return new(materials, archetypes);
    }

    private static void Optional(Writer w, uint id, float? value)
    {
        w.Bool(id, value.HasValue);
        if (value.HasValue) w.Float(id + 1, value.Value);
    }

    private static float? Optional(ref Reader r, uint id) => r.Bool(id) ? r.Float(id + 1) : null;

    private void ValidateKeys()
    {
        var materials = new HashSet<ushort>();
        foreach (var row in Materials)
            if (row.SourceName is null || !materials.Add(row.Key)) throw new InvalidDataException();
        var archetypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in Archetypes)
            if (row.SourceName is null || row.Key is null || !archetypes.Add(row.Key)) throw new InvalidDataException();
    }

    internal byte[] Encode()
    {
        ValidateKeys();
        using var data = new MemoryStream();
        using var w = new Writer(data);
        w.Write(0);
        w.Count(1, Materials.Length);
        foreach (var row in Materials)
        {
            w.U16(2, row.Key); w.Text(3, row.SourceName); w.Bool(4, row.IsFile);
            var m = row.Value;
            w.U16(5, m.Id); w.Text(6, m.Name); w.Text(7, m.Color); w.Text(8, m.Texture);
            w.Text(9, m.NormalTexture); w.Text(10, m.RoughnessTexture); w.Text(11, m.HeightTexture);
            Optional(w, 12, m.HeightBlendSharpness);
            w.Bool(14, m.Feather is not null);
            if (m.Feather is { } f) { Optional(w, 15, f.WidthMetres); Optional(w, 17, f.Breakup); }
            w.Int(19, (int)m.AntiTiling); w.Int(20, (int)m.Kind); Optional(w, 21, m.TilesPerMetre);
            w.Bool(23, m.Steep is not null);
            if (m.Steep is { } s) { w.U16(24, s.Material); Optional(w, 25, s.FromDegrees); Optional(w, 27, s.ToDegrees); }
        }
        w.Count(29, Archetypes.Length);
        foreach (var row in Archetypes)
        {
            w.Text(30, row.Key); w.Text(31, row.SourceName); w.Bool(32, row.IsFile);
            var a = row.Value;
            w.Text(33, a.Id); w.Text(34, a.Name); w.Text(35, a.MeshRef); w.Text(36, a.LodMeshRef);
            w.Int(37, a.SizeX); w.Int(38, a.SizeZ); w.Int(39, (int)a.CollisionKind);
            w.Bool(40, a.IsRoof); w.Bool(41, a.Interactive); w.Float(42, a.YawOffsetDegrees); w.Tags(43, a.Tags);
            w.Bool(45, a.WalkSurfaces is not null);
            if (a.WalkSurfaces is { } surfaces)
            {
                w.Count(46, surfaces.Count);
                foreach (var s in surfaces)
                {
                    w.Bool(47, s is not null);
                    if (s is null) continue;
                    w.Float(48, s.Height);
                    Optional(w, 49, s.MinX); Optional(w, 51, s.MaxX); Optional(w, 53, s.MinZ); Optional(w, 55, s.MaxZ);
                }
            }
            Optional(w, 57, a.CollisionHeight);
            w.Bool(59, a.CollisionBoxes is not null);
            if (a.CollisionBoxes is not { } boxes) continue;
            w.Count(60, boxes.Count);
            foreach (var b in boxes)
            {
                w.Bool(61, b is not null);
                if (b is null) continue;
                w.Float(62, b.MinX); w.Float(63, b.MaxX); w.Float(64, b.MinY); w.Float(65, b.MaxY);
                w.Float(66, b.MinZ); w.Float(67, b.MaxZ); w.Float(68, b.YawDegrees);
            }
        }
        data.Position = 0;
        w.Write(w.Fields);
        return data.ToArray();
    }

    internal static TileCatalogRows Decode(ReadOnlySpan<byte> data) => Decode(data, null);

    internal static TileCatalogRows DecodeFile(ReadOnlySpan<byte> data, string path) => Decode(data, path);

    private static TileCatalogRows Decode(ReadOnlySpan<byte> data, string? fileSource)
    {
        var r = new Reader(data);
        var materials = new Material[r.Count(1)];
        for (int i = 0; i < materials.Length; i++)
        {
            ushort key = r.U16(2);
            string source = r.RequiredText(3);
            bool isFile = r.Bool(4);
            materials[i] = new(key, fileSource ?? source, isFile, new GroundMaterial
            {
                Id = r.U16(5), Name = r.Text(6)!, Color = r.Text(7)!, Texture = r.Text(8),
                NormalTexture = r.Text(9), RoughnessTexture = r.Text(10), HeightTexture = r.Text(11),
                HeightBlendSharpness = Optional(ref r, 12),
                Feather = r.Bool(14) ? new() { WidthMetres = Optional(ref r, 15), Breakup = Optional(ref r, 17) } : null,
                AntiTiling = (GroundMaterialAntiTiling)r.Int(19), Kind = (GroundMaterialKind)r.Int(20),
                TilesPerMetre = Optional(ref r, 21),
                Steep = r.Bool(23) ? new() { Material = r.U16(24), FromDegrees = Optional(ref r, 25), ToDegrees = Optional(ref r, 27) } : null,
            });
        }
        var archetypes = new Archetype[r.Count(29)];
        for (int i = 0; i < archetypes.Length; i++)
        {
            string key = r.RequiredText(30);
            string source = r.RequiredText(31);
            bool isFile = r.Bool(32);
            archetypes[i] = new(key, fileSource ?? source, isFile, new TileObjectArchetype
            {
                Id = r.Text(33)!, Name = r.Text(34)!, MeshRef = r.Text(35)!, LodMeshRef = r.Text(36),
                SizeX = r.Int(37), SizeZ = r.Int(38), CollisionKind = (TileCollisionKind)r.Int(39),
                IsRoof = r.Bool(40), Interactive = r.Bool(41), YawOffsetDegrees = r.Float(42), Tags = r.Tags(43),
            });
            var a = archetypes[i].Value;
            if (r.Bool(45))
            {
                a.WalkSurfaces = [];
                for (int n = r.Count(46); n > 0; n--)
                    a.WalkSurfaces.Add(!r.Bool(47) ? null! : new TileWalkSurface
                    {
                        Height = r.Float(48), MinX = Optional(ref r, 49), MaxX = Optional(ref r, 51),
                        MinZ = Optional(ref r, 53), MaxZ = Optional(ref r, 55),
                    });
            }
            a.CollisionHeight = Optional(ref r, 57);
            if (!r.Bool(59)) continue;
            a.CollisionBoxes = [];
            for (int n = r.Count(60); n > 0; n--)
                a.CollisionBoxes.Add(!r.Bool(61) ? null! : new TileCollisionBox
                {
                    MinX = r.Float(62), MaxX = r.Float(63), MinY = r.Float(64), MaxY = r.Float(65),
                    MinZ = r.Float(66), MaxZ = r.Float(67), YawDegrees = r.Float(68),
                });
        }
        r.End();
        var rows = new TileCatalogRows(materials, archetypes);
        if (fileSource is null) rows.ValidateKeys();
        return rows;
    }
}
