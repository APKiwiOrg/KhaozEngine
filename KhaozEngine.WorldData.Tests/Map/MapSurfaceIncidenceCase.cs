using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>Small one-file maps whose records cross their neighbours in every way, whole or not.</summary>
internal static class MapSurfaceIncidenceCase
{
    const int Farthest = 9;

    internal static MapDocument Make(int index)
    {
        var dice = new MapGroundRandom(0x696e636964656e74UL, index);
        var document = new MapDocument { Id = "m", Bounds = new() { MinX = -640, MinZ = -640, MaxX = 640, MaxZ = 640 } };
        MapSurfaceSet set = document.Surfaces;
        (string Id, MapRational Unit, MapRowDirection Rows)[] frames =
            [("a", new(1, 1), MapRowDirection.PositiveZ), ("b", new(3, 2), MapRowDirection.NegativeZ), ("c", new(24, 1), MapRowDirection.PositiveZ)];
        foreach (var (id, unit, rows) in frames)
            set.Refs.Add(new(id, new(unit, new(1, 100), rows, MapHeightDatum.WorldY0), MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new('a', 64)));
        for (int i = 6 + dice.Below(6); i > 0; i--)
        {
            var key = new MapPatchKey(frames[dice.Below(3)].Id, dice.Below(2) - 1, dice.Below(2) - 1);
            int width = 1 + dice.Below(4), depth = 1 + dice.Below(4);
            if (!set.Patches.ContainsKey(key))
                set.Patches.Add(key, MapSurfaceSessionFolder.Flat(key, Start(ref dice, key.SlotX, width, key.SurfaceId), Start(ref dice, key.SlotZ, depth, key.SurfaceId), width, depth, 0));
        }
        MapPatchKey[] keys = [.. set.Patches.Keys];
        MapRecordRef[] names = Enumerable.Range(0, 5 + dice.Below(8)).Select(i => (i, dice.Below(keys.Length)))
            .Select(p => new MapRecordRef("r" + p.i, keys[p.Item2])).ToArray();
        for (int i = 0; i < names.Length; i++)
            set.Patches[names[i].Anchor].Records.Add(index % 4 == 1 ? Wall(ref dice, names, i) : Record(ref dice, names[i], names, keys, index % 8 == 7));
        return document;
    }

    // The cells of the last surface are so large that its patches have to stay near the middle to meet anything.
    static int Start(ref MapGroundRandom dice, long slot, int size, string surface)
    {
        int from = dice.Below(surface == "c" ? 3 : 64 - size);
        return slot < 0 && surface == "c" ? 64 - size - from : from;
    }

    internal static string Text(MapDocument document, bool backwards = false)
    {
        string text = JsonSerializer.Serialize(document, MapDocumentFile.CreateCompactOptions(MapDocRegistry.CreateDefault()));
        if (!backwards) return text;
        // The writer sorts the records of a patch, and the reader takes them in any order.
        JsonNode root = JsonNode.Parse(text)!;
        foreach (JsonNode? patch in root["surfacePatches"]!.AsArray())
            patch!["records"] = new JsonArray([.. patch["records"]!.AsArray().Reverse().Select(r => r!.DeepClone())]);
        return root.ToJsonString();
    }

    internal static string Answer(MapDocument document)
    {
        try
        {
            return string.Join(';', MapSurfaceTiledStore.BuildResidentIndex(document.Surfaces).Entries.Select(e => Key(e.Key) + "=" +
                string.Join(' ', e.IncidentRecords.Select(r => r.Id + "@" + Key(r.Anchor))) + "|" + string.Join(' ', e.SpaceIds)));
        }
        catch (MapExactOverflowException) { return "overflow"; }
    }

    static string Key(MapPatchKey key) => FormattableString.Invariant($"{key.SurfaceId},{key.SlotX},{key.SlotZ}");

    // Chains of two and three points, and strips between any two of them.
    static MapTopologyRecord Wall(ref MapGroundRandom dice, MapRecordRef[] names, int place) => place < 4
        ? new MapBoundaryChain(names[place].Id, MapChainKind.Authored, null, Points(ref dice, names[place], 2 + dice.Below(2), false).Select(v => new MapChainVertex(v, null)).ToArray())
        : new MapWallStrip(names[place].Id, names[dice.Below(4)], names[dice.Below(4)], MapStripFacing.Front, 1);

    static MapTopologyRecord Record(ref MapGroundRandom dice, MapRecordRef name, MapRecordRef[] names, MapPatchKey[] keys, bool far)
    {
        switch (dice.Below(9))
        {
            case 0:
            case 1:
            case 2:
                return new MapBoundaryChain(name.Id, MapChainKind.Authored, null, Points(ref dice, name, 2 + dice.Below(3), far).Select(v => new MapChainVertex(v, null)).ToArray());
            case 3:
                MapLatticeVertex[] ends = Points(ref dice, name, 4, far);
                return new MapSurfaceSeam(name.Id, new(name.Anchor, ends[0], ends[1]), new(name.Anchor, ends[2], ends[3]), [(ends[0], ends[2]), (ends[1], ends[3])]);
            case 4: return new MapCavePortal(name.Id, Ref(ref dice, names), Ref(ref dice, names), Points(ref dice, name, 2 + dice.Below(2), far), Ref(ref dice, names), null);
            case 5: return new MapHorizontalOpening(name.Id, keys[dice.Below(keys.Length)], Cells(ref dice));
            case 6:
                return new MapSpaceFootprint(name.Id, Ref(ref dice, names), keys[dice.Below(keys.Length)], Cells(ref dice),
                    new(MapBoundKind.SupportFloor, name.Anchor.SurfaceId, null), new(MapBoundKind.OpenTop, null, null));
            case 7: return new MapWallStrip(name.Id, Ref(ref dice, names), Ref(ref dice, names), MapStripFacing.Front, 1);
            default: return new MapVerticalLink(name.Id, Ref(ref dice, names), Ref(ref dice, names), Refs(ref dice, names), Refs(ref dice, names), Refs(ref dice, names));
        }
    }

    // One in nine names nothing.
    static MapRecordRef Ref(ref MapGroundRandom dice, MapRecordRef[] names) =>
        dice.Chance(Farthest) ? new("nobody", names[0].Anchor) : names[dice.Below(names.Length)];

    static MapRecordRef[] Refs(ref MapGroundRandom dice, MapRecordRef[] names)
    {
        var refs = new MapRecordRef[dice.Below(3)];
        for (int i = 0; i < refs.Length; i++) refs[i] = Ref(ref dice, names);
        return refs;
    }

    // Most points lie on corners and halves near the patches, so lines meet corners and edges exactly.
    static MapLatticeVertex[] Points(ref MapGroundRandom dice, MapRecordRef name, int count, bool far)
    {
        var points = new MapLatticeVertex[count];
        for (int i = 0; i < count; i++)
        {
            int parts = dice.Chance(3) ? 2 + dice.Below(3) : 1;
            long x = (dice.Below(180) - 60) * parts + (parts == 1 ? 0 : 1), z = (dice.Below(180) - 60) * parts;
            if (far && dice.Chance(6)) x = long.MaxValue - dice.Below(3);
            points[i] = new(name.Anchor.SurfaceId, MapLatticeAddress.Create(x, z, parts));
        }
        return points;
    }

    static int[] Cells(ref MapGroundRandom dice)
    {
        var cells = new SortedSet<int>();
        for (int i = 1 + dice.Below(12); i > 0; i--) cells.Add(dice.Below(4096));
        return [.. cells];
    }
}
