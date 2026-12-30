using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.Tests.MapDoc.Spaces;

internal static class MapRoundRoomFixtures
{
    static readonly MapLatticeFrame Metre = new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0);

    internal static MapWaterDomainDoc Outline(double x, double z, double radius, int corners)
    {
        const int units = 100;
        var points = Enumerable.Range(0, corners).Select(i =>
        {
            double angle = 2 * Math.PI * i / corners;
            return MapLatticeAddress.Corner((long)Math.Round((x + radius * Math.Cos(angle)) * units),
                (long)Math.Round((z + radius * Math.Sin(angle)) * units));
        }).ToArray();
        return new(Metre with { CellUnitMetres = new(1, units) }, [], [new(points)]);
    }

    internal static MapScopedSurfaces View(int roomCount, int corners, int diameter, int cellMetres)
    {
        int across = (int)Math.Ceiling(Math.Sqrt(roomCount));
        int cells = (across * diameter + cellMetres - 1) / cellMetres;
        var key = new MapPatchKey("floor", 0, 0);
        var set = new MapSurfaceSet();
        set.Refs.Add(new("floor", Metre with { CellUnitMetres = new(cellMetres, 1) },
            MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, new string('0', 64)));
        var patch = new MapSurfacePatch
        {
            Key = key, Width = cells, Depth = cells, Heights = new int[(cells + 1) * (cells + 1)],
            Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, default, 0, default, default), cells * cells).ToArray(),
            Presence = new ulong[(cells * cells + 63) / 64],
        };
        int[] slots = Enumerable.Range(0, cells * cells).Select(i => 64 * (i / cells) + i % cells).ToArray();
        foreach (int slot in slots) patch.SetPresent(slot % 64, slot / 64, true);
        var parent = new MapRecordRef("exterior", key);
        patch.Records.Add(new MapSpaceDoc(parent.Id, MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceFootprint("footprint", parent, key, slots,
            new(MapBoundKind.SupportFloor, "floor", null), new(MapBoundKind.OpenTop, null, null)));
        for (int i = 0; i < roomCount; i++)
        {
            var room = new MapRecordRef(FormattableString.Invariant($"room-{i:D2}"), key);
            var prism = FormattableString.Invariant($"prism-{i:D2}");
            var outline = Outline((i % across + 0.5) * diameter, (i / across + 0.5) * diameter,
                diameter * 0.49, corners);
            patch.Records.Add(new MapSpaceDoc(room.Id, MapSpaceKind.Room, parent, null, [], [], [], []));
            patch.Records.Add(new MapPrismDomain(prism, 1, room, parent, "", "storey", outline, 1, 3));
        }
        set.Patches.Add(key, patch);
        return MapScopedSurfaces.CompleteEffective(new(set, new Dictionary<string, MapEffectiveTransform>(),
            new string('0', 64), [new(1, "storey", "Storey", null)]));
    }

    internal static MapWaterSet Water(int extent)
    {
        var water = new MapWaterSet();
        water.Media.Add(new("water", MapWaterMediumKind.Water, 0.75f));
        water.Bodies.Add(new("pool", 2, "water", "surface",
            new(Metre, [new(1, 1, extent - 1, extent - 1)], []), [new("room-00", new("floor", 0, 0))]));
        return water;
    }
}
