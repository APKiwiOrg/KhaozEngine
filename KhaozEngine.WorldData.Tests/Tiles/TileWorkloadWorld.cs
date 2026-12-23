using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>The world of the tile read workload: a named folder, or 30 generated regions around zero with four planes, relief, paths, a river across the seams of twelve regions, upper storeys in ten, 6,720 walls, trees, dressings, roofs and decks of 160 archetypes, and one clearance rule.</summary>
internal sealed class TileWorkloadWorld
{
    private const int Size = TileRegion.Size, ObjectsPerRegion = 224;
    private const ushort Grass = 1, Paving = 4, Water = 5;

    private readonly Func<TileWorldDocument> _load;

    private TileWorkloadWorld(TileWorldCatalogs catalogs, Func<TileWorldDocument> load) =>
        (Catalogs, _load, Document) = (catalogs, load, load());

    internal TileWorldCatalogs Catalogs { get; }
    internal TileWorldDocument Document { get; }

    /// <summary>Another document with the same content and without a native copy.</summary>
    internal TileWorldDocument Load() => _load();

    internal static TileWorkloadWorld Generate()
    {
        var catalogs = Kinds();
        return new(catalogs, () => Generate(catalogs));
    }

    internal static TileWorkloadWorld Read(string folder)
    {
        var catalogs = TileWorldCatalogs.Load(TileWorldFile.Load(folder).CatalogPaths
            .Select(path => Path.GetFullPath(Path.Combine(folder, path))));
        return new(catalogs, () =>
        {
            var document = TileWorldFile.Load(folder);
            if (document.Clearance is not { Rules.Count: > 0 }) SetRule(document, CommonTags(document, catalogs));
            return document;
        });
    }

    /// <summary>Tiles of plane 0 along the rows in the middle of each region, as the loops over a region visit them.</summary>
    internal (int X, int Z)[] Spots()
    {
        const int count = TileRegion.TileCount;
        RegionCoord[] regions = [.. Document.Regions.Keys];
        int run = (count + regions.Length - 1) / regions.Length;
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            int tile = (count - run) / 2 + i % run;
            return (regions[i / run].OriginX + tile % Size, regions[i / run].OriginZ + tile / Size);
        })];
    }

    /// <summary>The same tiles, with the anchor of an object that has a deck in each fourth place.</summary>
    internal (int X, int Z)[] DeckSpots()
    {
        var spots = Spots();
        TileObject[] decks = [.. Document.AllObjects().Where(placed =>
            placed.Plane == 0 && Catalogs.Archetype(placed.ArchetypeId)?.WalkSurfaces is not null)];
        for (int i = 0; decks.Length > 0 && i < spots.Length; i += 4) spots[i] = (decks[i / 4 % decks.Length].X, decks[i / 4 % decks.Length].Z);
        return spots;
    }

    /// <summary>The same small mesh for each archetype, so that a private world needs none of its own.</summary>
    internal TileClearanceRuleRows.Meshes Meshes() =>
        new([.. Catalogs.Archetypes.Values.Select(archetype => archetype.MeshRef).Distinct().Select(TileProductFixture.Mesh)]);

    /// <summary>Writes the rows of a full publication and their index.</summary>
    internal void Write(string folder)
    {
        var image = TileLiveImage.Capture(Document, Catalogs, TileReadScope.Full);
        Assert.Equal(TileLiveIssue.None, image.Issue);
        var index = new StringBuilder();
        Line("tile_size", Document.TileSize);
        Line("plane_height", Document.PlaneHeight);
        Line("planes", Document.PlaneCount);
        Line("objects", Document.AllObjects().Count());
        Line("archetypes", Catalogs.Archetypes.Count);
        Line("header", Save("header.rows", image.Header), image.Header.Length);
        Line("catalog", Save("catalog.rows", image.Catalog), image.Catalog.Length);
        for (int i = 0; i < image.Regions.Length; i++)
        {
            var region = image.Regions[i];
            Line("region", Save($"region-{i:000}.rows", region.Rows), region.Rows.Length, region.Coord.Rx, region.Coord.Rz);
        }
        File.WriteAllText(Path.Combine(folder, "world.tsv"), index.ToString());

        string Save(string name, ReadOnlySpan<byte> rows)
        {
            File.WriteAllBytes(Path.Combine(folder, name), rows);
            return name;
        }

        void Line(params object[] fields) =>
            index.AppendJoin('\t', fields.Select(field => Convert.ToString(field, CultureInfo.InvariantCulture))).Append('\n');
    }

    private static TileWorldCatalogs Kinds()
    {
        (string Tag, int Count)[] families = [("wall", 60), ("tree", 44), ("dressing", 40), ("roof", 10), ("deck", 6)];
        var catalogs = TileWorldCatalogs.LoadJson(JsonSerializer.Serialize(new
        {
            materials = new[] { "grass", "soil", "rock", "paving", "water" }.Select((name, i) => new { id = i + 1, name, color = "#ffffff" }),
            archetypes = families.SelectMany(family => Enumerable.Range(0, family.Count).Select(i =>
                new { id = $"{family.Tag}-{i}", name = family.Tag, meshRef = $"{family.Tag}-{i}.glb", tags = new[] { family.Tag } })),
        }), "workload");
        catalogs.Materials[Water].Kind = GroundMaterialKind.Water;
        foreach (var (kind, i) in catalogs.Archetypes.Values.Select((kind, i) => (kind, i)))
            switch (kind.Name)
            {
                case "wall":
                    kind.CollisionKind = i % 4 == 0 ? TileCollisionKind.WallCorner : TileCollisionKind.Wall;
                    break;
                case "tree":
                    kind.CollisionKind = TileCollisionKind.Solid;
                    kind.SizeX = kind.SizeZ = 1 + i % 2;
                    break;
                case "dressing":
                    kind.YawOffsetDegrees = i * 7;
                    break;
                case "roof":
                    (kind.IsRoof, kind.SizeX, kind.SizeZ) = (true, 6, 6);
                    break;
                case "deck":
                    (kind.SizeX, kind.SizeZ, kind.WalkSurfaces) = (3, 6, [new() { Height = 0.4f + i % 3 * 0.3f }]);
                    break;
            }
        return catalogs;
    }

    private static TileWorldDocument Generate(TileWorldCatalogs catalogs)
    {
        var random = new Random(67);
        string[] kinds = [.. catalogs.Archetypes.Keys];
        var document = new TileWorldDocument { PlaneCount = 4 };
        for (int rz = -2; rz <= 2; rz++)
            for (int rx = -3; rx <= 2; rx++)
            {
                var region = document.GetOrCreateRegion(new(rx, rz));
                AddGround(region);
                if ((rx - rz) % 3 == 0) AddStoreys(document, region);
                AddObjects(document, region, kinds, random);
            }
        SetRule(document, ("dressing", "wall"));
        return document;
    }

    private static void AddGround(TileRegion region)
    {
        var ground = region.Planes[0];
        for (int i = 0; i < TileRegion.TileCount; i++)
        {
            int x = region.Coord.OriginX + i % Size, z = region.Coord.OriginZ + i / Size;
            bool wet = Math.Abs(z + 12 - Wave(x, 50, 24)) < 5;
            ground.HeightsOrAlloc()[i] = (short)(Wave(x, 90, 260) + Wave(z, 70, 190) + Wave(x + 2 * z, 23, 45));
            ground.UnderlayOrAlloc()[i] = wet ? Water : (ushort)(Grass + Wave(x + 3 * z, 60, 2));
            if (wet) ground.SettingsOrAlloc()[i] = (byte)TileSettings.Blocked;
            else if ((x * 13 + z * 29) % 97 == 0) ground.SettingsOrAlloc()[i] = (byte)TileSettings.NoDraw;
            else if (Wave(x + z / 3, 20, 20) < 2)
            {
                ground.OverlayOrAlloc()[i] = Paving;
                ground.OverlayShapeOrAlloc()[i] = (byte)((x + z) & 3);
                ground.OverlayRotationOrAlloc()[i] = (byte)(z & 3);
            }
        }
    }

    /// <summary>A floor with its own heights on plane 1 and a smaller one with derived heights on plane 2.</summary>
    private static void AddStoreys(TileWorldDocument document, TileRegion region)
    {
        document.FillDerivedHeights(region, 1);
        foreach (var (plane, from, to) in new[] { (1, 20, 44), (2, 24, 36) })
            for (int z = from; z < to; z++)
                for (int x = from; x < to; x++)
                    region.Planes[plane].UnderlayOrAlloc()[TilePlaneData.Index(x, z)] = Grass;
    }

    /// <summary>One object in most cells of four by four tiles, and two dressings that stand inside a wall.</summary>
    private static void AddObjects(TileWorldDocument document, TileRegion region, string[] kinds, Random random)
    {
        const int cell = 4, cells = Size / cell, inWalls = 2;
        for (int i = 0; i < ObjectsPerRegion - inWalls; i++)
        {
            int at = i * 37 % (cells * cells);
            document.AddObject(kinds[random.Next(kinds.Length)], region.Coord.OriginX + at % cells * cell + random.Next(2),
                region.Coord.OriginZ + at / cells * cell + random.Next(2), i % 8 == 7 ? 1 : 0, random.Next(4));
        }
        foreach (var wall in region.Objects.Where(placed => placed.Plane == 0 && placed.ArchetypeId.StartsWith("wall", StringComparison.Ordinal))
            .Take(inWalls).ToArray())
            document.AddObject("dressing-0", wall.X, wall.Z, 0, 0);
    }

    /// <summary>A line that climbs to the height and back again, the same on every platform.</summary>
    private static int Wave(int at, int length, int height)
    {
        int phase = RegionCoord.FloorMod(at, 2 * length);
        return Math.Min(phase, 2 * length - phase) * height / length;
    }

    /// <summary>The two tags that most objects carry.</summary>
    private static (string Subject, string Obstacle) CommonTags(TileWorldDocument document, TileWorldCatalogs catalogs)
    {
        string[] tags = [.. document.AllObjects().SelectMany(placed => catalogs.Archetype(placed.ArchetypeId)?.Tags ?? [])
            .CountBy(tag => tag).OrderByDescending(tag => tag.Value).ThenBy(tag => tag.Key, StringComparer.Ordinal).Select(tag => tag.Key)];
        return (tags[0], tags[1]);
    }

    private static void SetRule(TileWorldDocument document, (string Subject, string Obstacle) tags) =>
        document.SetClearance(new("meshes", rules: [new("workload", [tags.Subject], [tags.Obstacle])]));
}
