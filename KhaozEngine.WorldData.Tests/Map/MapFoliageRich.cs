using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using static KhaozEngine.Tests.WorldData.MapReading.JsonTree;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapFoliageRich
{
    static readonly string[] Reals = ["-0", "-0.0", "-0e-5", "0.25", "1e+1", "2.500E-1", "1.000000059604644775390625"];
    static readonly string[] Ids = ["oak", "asset+", @"\uD800\uDC00", @"\uE014", "branch"];
    static readonly string[] Owners = ["Placement", "Surface", "Record", "Marker"];
    static readonly string[] Clearance = ["Solid", "Door", "RoofAbove"];
    static readonly (int X, int Z)[] Keys = [(1, 0), (0, 1), (1, 1), (2, 1), (0, 2)];
    static readonly (int X, int Z)[] Regions = [(1, 0), (0, 0), (2, -2)];

    static string Index(int value) => value.ToString(CultureInfo.InvariantCulture);
    static JsonTree List(int count, Func<int, JsonTree> emit) => Array(Enumerable.Range(0, count).Select(emit));
    static JsonTree Flag(Dice roll) => Raw(roll.Below(2) == 0 ? "true" : "false");
    static JsonTree Point((int X, int Z) value) => Object(("x", Number(value.X)), ("z", Number(value.Z)));

    static JsonTree Binding(Dice roll)
    {
        string id = roll.Pick(Ids);
        if (roll.Below(2) == 0) return Object(("surfaceId", Text(id)), ("kind", Text("Surface")));
        return Object(("searchBelow", Number(1 + roll.Below(4))), ("spaceId", Text(id)),
            ("referenceY", Raw(roll.Pick(Reals))), ("searchAbove", Number(roll.Below(4))), ("kind", Text("Space")));
    }

    static JsonTree Owner(Dice roll, int index) =>
        Object(("scope", Text("World")), ("id", Text("owner-" + Index(index))), ("kind", Text(roll.Pick(Owners))));

    static JsonTree Footprint(Dice roll)
    {
        int x = roll.Below(12);
        int z = roll.Below(12);
        return Object(("minX", Number(x)), ("minZ", Number(z)), ("maxX", Number(x + 8)), ("maxZ", Number(z + 8)));
    }

    static JsonTree Models(Dice roll) => List(1 + roll.Below(3), index =>
        Object(("assetId", Text(roll.Pick(Ids) + Index(index))), ("weight", Number(1 + roll.Below(20)))));

    static void Materials(List<(string, JsonTree)> row, Dice roll)
    {
        var allowed = new List<JsonTree>();
        var declared = new List<JsonTree>();
        for (int i = 0, count = roll.Below(4); i < count; i++)
        {
            int material = 1 + i * 72;
            declared.Add(Object(("resourceId", Text(roll.Pick(Ids))), ("kind", Text(roll.Below(2) == 0 ? "Water" : "Ordinary")),
                ("id", Number(material))));
            if (roll.Below(2) == 0) allowed.Add(Number(material));
        }
        roll.Shuffle(declared);
        row.Add(("materials", Array(declared)));
        row.Add(("allowedVisibleMaterials", Array(allowed)));
    }

    static JsonTree Rules(Dice roll) => List(roll.Below(4), index =>
    {
        var row = new List<(string, JsonTree)>
        {
            ("id", Text("rule-" + Index(index))),
            ("kind", Text(roll.Pick(Clearance))),
            ("assetId", Text(roll.Pick(Ids))),
            ("footprint", Footprint(roll)),
        };
        if (roll.Below(2) == 0) row.Add(("placementTag", Text(roll.Pick(Ids))));
        roll.Shuffle(row);
        return Object(row.ToArray());
    });

    static JsonTree Masks(Dice roll) => List(roll.Below(3), index =>
        Object(("id", Text("mask-" + Index(index))), ("kind", Text(roll.Pick(Clearance))), ("support", Binding(roll)),
            ("footprint", Footprint(roll)), ("owner", Owner(roll, index))));

    static JsonTree Supports(Dice roll) => List(roll.Below(3), index =>
        Object(("support", Binding(roll)), ("owner", Owner(roll, index))));

    static JsonTree Ordinals(Dice roll) => List(roll.Below(4), index =>
        Object(("surfaceId", Text(roll.Pick(Ids) + Index(index))), ("ordinal", Number(roll.Below(8)))));

    static string PackHash(int group) => new((char)('a' + group), 64);

    static JsonTree Chunks(Dice roll, string id, List<JsonTree>? packs)
    {
        int count = roll.Below(Keys.Length + 1);
        if (count == 0) return Array([]);
        int start = roll.Below(Keys.Length - count + 1);
        int groups = 1 + roll.Below(Math.Min(count, 3));
        int[] sizes = new int[3];
        var rows = new List<JsonTree>(count);
        byte[] density = new byte[1024];
        for (int i = 0; i < count; i++)
        {
            var key = Keys[start + i];
            System.Array.Fill(density, (byte)roll.Below(256));
            var row = new List<(string, JsonTree)> { ("x", Number(key.X)), ("z", Number(key.Z)) };
            if (packs is null) row.Add(("density", Text(Convert.ToBase64String(density))));
            else
            {
                int group = i % groups;
                var ownerRegion = Regions[group];
                int members = 1 + roll.Below(3);
                row.Add(("layerId", Text(id)));
                row.Add(("ownerRegion", Point(ownerRegion)));
                row.Add(("regions", List(members, member => Point((ownerRegion.X + member, ownerRegion.Z)))));
                row.Add(("sha256", Text(Convert.ToHexStringLower(SHA256.HashData(density)))));
                row.Add(("packSha256", Text(PackHash(group))));
                row.Add(("dataOffset", Number(52 + 1064L * sizes[group]++)));
            }
            roll.Shuffle(row);
            rows.Add(Object(row.ToArray()));
        }
        if (packs is not null)
            for (int i = 0; i < groups; i++)
                packs.Add(Object(("layerId", Text(id)), ("region", Point(Regions[i])), ("payloadSha256", Text(PackHash(i))),
                    ("chunkCount", Number(sizes[i])), ("byteLength", Number(12 + 1064L * sizes[i]))));
        roll.Shuffle(rows);
        return Array(rows);
    }

    static JsonTree Layer(Dice roll, int index, List<JsonTree>? packs)
    {
        string id = roll.Pick(Ids) + Index(index);
        var row = new List<(string, JsonTree)>
        {
            ("payloadVersion", Number(1)),
            ("id", Text(id)),
            ("support", Binding(roll)),
            ("originX", Raw(roll.Pick(Reals))),
            ("originZ", Raw(roll.Pick(Reals))),
            ("cellSize", Number(1 + roll.Below(8))),
            ("width", Number(96 + roll.Below(88))),
            ("depth", Number(96 + roll.Below(88))),
            ("rowDirection", Text("PositiveZ")),
            ("seed", Number(unchecked((int)roll.Roll()))),
            ("spacing", Number(1 + roll.Below(8))),
            ("scaleMin", Raw("5e-1")),
            ("scaleMax", Number(1 + roll.Below(4))),
            ("rootOffset", Raw(roll.Pick(Reals))),
            ("models", Models(roll)),
            ("policy", Object(("version", Number(1)), ("id", Text("legacy-tile")),
                ("normalBoundaryHeight", Raw(roll.Pick(Reals))))),
            ("excludeIndoors", Flag(roll)),
            ("excludeSolidObjects", Flag(roll)),
            ("doorClearance", Number(roll.Below(5))),
            ("edgeFade", Number(roll.Below(5))),
            ("compatibilityOrdinals", Ordinals(roll)),
            ("clearanceRules", Rules(roll)),
            ("exceptionMasks", Masks(roll)),
            ("ownerSupports", Supports(roll)),
            ("chunks", Chunks(roll, id, packs)),
        };
        Materials(row, roll);
        roll.Shuffle(row);
        return Object(row.ToArray());
    }

    internal static JsonTree Make(uint seed, bool stored)
    {
        var roll = new Dice(seed + 0xa738b6c1U);
        var packs = new List<JsonTree>();
        var layers = new List<JsonTree>();
        int count = seed % 16 == 0 ? 0 : 1 + roll.Below(3);
        for (int i = 0; i < count; i++) layers.Add(Layer(roll, i, stored ? packs : null));
        roll.Shuffle(layers);
        var root = new List<(string, JsonTree)> { ("payloadVersion", Number(1)), ("layers", Array(layers)) };
        if (stored)
        {
            roll.Shuffle(packs);
            root.Add(("packs", Array(packs)));
        }
        roll.Shuffle(root);
        return Object(root.ToArray());
    }
}
