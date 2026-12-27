using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed partial class TileWorldWriteClockTests
{
    private static readonly RegionCoord Home = default, East = new(1, 0), Spare = new(2, 0), New = new(3, 0);
    private const int Header = 1 << (int)TileWorldPart.Header;
    private const int Foliage = 1 << (int)TileWorldPart.Foliage;
    private const int Clearance = 1 << (int)TileWorldPart.Clearance;

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string state in new[] { "lent", "loaded", "unmarked" })
        {
            foreach (string operation in WorldWrites.Keys) data.Add(operation, state);
            foreach (string list in state == "lent" ? ListOwners : RegionLists)
                foreach (string operation in ListWrites)
                    if (operation != "SortDefault" || list is "object tags" or "marker tags" or "catalog paths")
                        data.Add($"{list}/{operation}", state);
        }
        foreach (string operation in Commands.Keys) data.Add(operation, "history");
        data.Add("last object then first", "lent");
        data.Add("save clean", "lent");
        return data;
    }

    [NativeTheory]
    [MemberData(nameof(Cases))]
    public void AWriteIsCollectedFromThePreviousVersion(string operation, string state)
    {
        var world = new ClockWorld(state);
        if (state == "history") RunHistory(world, Commands[operation](world));
        else if (operation == "last object then first")
        {
            world.Region.Objects.RemoveAt(1);
            world.Check(true, () => world.Region.Objects.RemoveAt(0), Edit());
            Assert.True(world.Region.ObjectRows.IsMarked);
            Assert.Equal(0UL, world.Region.ObjectRows.Token);
            world.Check(true, () => world.Region.Objects.Add(new TileObject()), Edit());
        }
        else if (operation == "save clean") CheckCleanSave(world);
        else if (WorldWrites.TryGetValue(operation, out var make))
        {
            var test = make(world);
            world.Check(state == "lent", test.Action, test.Change);
        }
        else CheckList(world, operation, state == "lent");
    }

    private static void CheckCleanSave(ClockWorld world)
    {
        using var files = new TempDir();
        string path = files.Sub("clock");
        TileWorldFile.Save(world.Doc, path);
        world.Check(true, () => TileWorldFile.Save(world.Doc, path), None);
    }

    private sealed class ClockWorld
    {
        internal readonly TileWorldDocument Doc = new() { Id = "clocks", PlaneCount = 2 };
        internal readonly TileRowWriter Writer = new();
        internal readonly TileRegion Region;
        internal TilePlaneData Plane => Region.Plane(0);
        internal TileObject Item => Region.Objects[0];
        internal TileMarker Marker => Region.Markers[0];
        private readonly bool _marked;

        internal ClockWorld(string state)
        {
            _marked = state != "unmarked";
            Region = state == "loaded" ? new TileRegion(Home, Doc.PlaneCount) : Doc.GetOrCreateRegion(Home);
            Plane.Heights = new TileLayer<short>(TileRegion.TileCount);
            Plane.Heights[0] = 4;
            Plane.Underlay = new TileLayer<ushort>(TileRegion.TileCount);
            Plane.Underlay[0] = 1;
            Plane.Overlay = new TileLayer<ushort>(TileRegion.TileCount);
            Plane.Overlay[0] = 1;
            Plane.OverlayShape = new TileLayer<byte>(TileRegion.TileCount);
            Plane.OverlayShape[0] = 1;
            Plane.OverlayRotation = new TileLayer<byte>(TileRegion.TileCount);
            Plane.OverlayRotation[0] = 1;
            Plane.Settings = new TileLayer<byte>(TileRegion.TileCount);
            Plane.Settings[0] = 1;
            Region.Objects.AddRange([new TileObject { Id = 1, ArchetypeId = "z", X = 1, Z = 1, Tags = ["z", "a"] },
                new TileObject { Id = 2, ArchetypeId = "a", X = 3, Z = 3 }]);
            Region.Markers.AddRange([new TileMarker { Name = "z-gate", X = 1, Z = 1, Tags = ["z", "a"] },
                new TileMarker { Name = "a-gate", X = 3, Z = 3 }]);
            if (state == "loaded") Doc.AttachRegion(Region);
            Doc.NextObjectId = 3;
            Doc.RebuildObjectIndex();
            if (state == "loaded")
            {
                Doc.AttachRegion(new TileRegion(East, Doc.PlaneCount));
                Doc.AttachRegion(new TileRegion(Spare, Doc.PlaneCount));
            }
            else
            {
                Doc.GetOrCreateRegion(East);
                Doc.GetOrCreateRegion(Spare);
            }
            Doc.CatalogPaths.AddRange(["z", "a"]);
            Doc.SetFoliageLayer(Grass("existing"));
            if (state == "lent") Doc.Collect(null, null, Writer);
        }

        internal void Check(bool lendFirst, Action operation, Change wanted)
        {
            if (lendFirst) Doc.Collect(null, null, Writer);
            ulong before = Doc.Now;
            var priorRegions = Doc.Regions.Values.ToDictionary(r => r.Coord, r => (r.ChangedAt, r.EditedAt));
            var basis = new TileVersion(before);
            operation();

            var delta = Doc.Collect(basis, basis, Writer);
            var loaded = _marked || !wanted.NeedsMark ? wanted.Loaded : [];
            Assert.Equal(loaded, delta.Loaded.Select(r => r.Region.Coord));
            Assert.Equal(wanted.Departed, delta.Departed.Keys);
            Assert.Equal(wanted.Parts, delta.Parts);
            Assert.Equal(Doc.Now, delta.At);
            Assert.Equal(loaded.Length != 0 || wanted.Departed.Length != 0 || wanted.Parts != 0, Doc.Now > before);

            foreach (TileRegion region in Doc.Regions.Values)
            {
                var prior = priorRegions.GetValueOrDefault(region.Coord);
                bool touched = loaded.Contains(region.Coord);
                Assert.Equal(touched, region.ChangedAt > before);
                Assert.Equal(touched && wanted.Edited, region.EditedAt > before);
                if (!touched) Assert.Equal(prior, (region.ChangedAt, region.EditedAt));
                else if (!wanted.Edited) Assert.Equal(prior.EditedAt, region.EditedAt);
            }
            foreach (var key in wanted.Departed)
                Assert.True(Doc.UnloadedRegionHashes.EditedSince(key, before));
            foreach (TileWorldPart part in Enum.GetValues<TileWorldPart>())
                Assert.Equal((wanted.Parts & (1 << (int)part)) != 0, Doc.ChangedAt(part) > before);
        }
    }

    private sealed record Change(RegionCoord[] Loaded, RegionCoord[] Departed, int Parts, bool Edited, bool NeedsMark);
    private static readonly Change None = new([], [], 0, false, false);
    private static Change Edit(int parts = 0, bool marked = true) => new([Home], [], parts, true, marked);
    private static Change Cross() => new([Home, East], [], 0, true, true);
    private static Change Part(int parts) => None with { Parts = parts };
    private static Change Trim() => new([Home], [], 0, false, false);
    private static Change Drop(RegionCoord coord) => new([], [coord], 0, true, false);
    private static Change Join(RegionCoord coord) => new([coord], [], 0, true, false);

    private static TileFoliageLayer Grass(string id) => new(id, 0, 0, 0, 1, 1, 1, [1], 1, 1, 1, 1, 0, [new("grass", 1)], allowedUnderlays: [1]);

    private static readonly Dictionary<string, Func<ClockWorld, (Action Action, Change Change)>> WorldWrites = new()
    {
        [nameof(TileWorldDocument.SetUnderlay)] = w => (() => w.Doc.SetUnderlay(1, 1, 0, 2), Edit()),
        [nameof(TileWorldDocument.SetOverlay)] = w => (() => w.Doc.SetOverlay(1, 1, 0, 2), Edit()),
        [nameof(TileWorldDocument.SetOverlayShape)] = w => (() => w.Doc.SetOverlayShape(1, 1, 0, TileOverlayShape.CornerQuarter), Edit()),
        [nameof(TileWorldDocument.SetOverlayRotation)] = w => (() => w.Doc.SetOverlayRotation(1, 1, 0, 2), Edit()),
        [nameof(TileWorldDocument.SetSettings)] = w => (() => w.Doc.SetSettings(1, 1, 0, TileSettings.Indoors), Edit()),
        [nameof(TileWorldDocument.SetCornerHeightCm)] = w => (() => w.Doc.SetCornerHeightCm(1, 1, 0, 9), Edit()),
        [nameof(TileWorldDocument.TrySetCornerHeightCm)] = w => (() => Assert.True(w.Doc.TrySetCornerHeightCm(1, 1, 0, 9)), Edit()),
        [nameof(TileWorldDocument.FillDerivedHeights)] = w => (() => w.Doc.FillDerivedHeights(w.Region, 1), Edit(marked: false)),
        ["layer index"] = w => (() => w.Plane.Underlay![3] = 2, Edit()),
        ["plane slot"] = w => (() => w.Region.Planes[1] = new(), Edit(marked: false)),
        [nameof(TilePlaneData.Heights)] = w => (() => w.Plane.Heights = null, Edit(marked: false)),
        [nameof(TilePlaneData.Underlay)] = w => (() => w.Plane.Underlay = null, Edit(marked: false)),
        [nameof(TilePlaneData.Overlay)] = w => (() => w.Plane.Overlay = null, Edit(marked: false)),
        [nameof(TilePlaneData.OverlayShape)] = w => (() => w.Plane.OverlayShape = null, Edit(marked: false)),
        [nameof(TilePlaneData.OverlayRotation)] = w => (() => w.Plane.OverlayRotation = null, Edit(marked: false)),
        [nameof(TilePlaneData.Settings)] = w => (() => w.Plane.Settings = null, Edit(marked: false)),
        [nameof(TileRegion.Dirty)] = w => (() => w.Region.Dirty = !w.Region.Dirty, None),
        ["layer trim"] = w => ZeroLayer(w, () => w.Plane.Trim(0)),
        ["region trim"] = w => ZeroLayer(w, w.Region.Trim),
        [nameof(TileWorldDocument.AllocateObjectId)] = w => (() => w.Doc.AllocateObjectId(), Part(Header)),
        [nameof(TileWorldDocument.RemoveObject)] = w => (() => Assert.True(w.Doc.RemoveObject(w.Item.Id)), Edit()),
        [nameof(TileWorldDocument.MoveObject)] = w => (() => w.Doc.MoveObject(w.Item.Id, East.OriginX, 1, 0), Cross()),
        [nameof(TileWorldDocument.SetMarker)] = w => (() => w.Doc.SetMarker(w.Marker.Name, East.OriginX, 1, 0), Cross()),
        [nameof(TileWorldDocument.RemoveMarker)] = w => (() => Assert.True(w.Doc.RemoveMarker(w.Marker.Name)), Edit()),
        [nameof(TileWorldDocument.RebuildObjectIndex)] = w => (w.Doc.RebuildObjectIndex, None),
        [nameof(TileWorldDocument.GetOrCreateRegion)] = w => (() => w.Doc.GetOrCreateRegion(New), Join(New)),
        ["existing region"] = w => (() => Assert.Same(w.Region, w.Doc.GetOrCreateRegion(Home)), None),
        [nameof(TileWorldDocument.RemoveRegion)] = w => (() => Assert.True(w.Doc.RemoveRegion(Home)), Drop(Home)),
        ["removed region write"] = w =>
        {
            Assert.True(w.Doc.RemoveRegion(Home));
            var item = w.Item;
            return (() => item.X++, None);
        },
        ["removed layer write"] = w =>
        {
            var layer = w.Plane.Underlay!;
            w.Plane.Underlay = null;
            return (() => layer[0]++, None);
        },
        ["removed marker write"] = w =>
        {
            var marker = w.Marker;
            w.Region.Markers.Remove(marker);
            return (() => marker.X++, None);
        },
        ["removed tags write"] = w =>
        {
            var tags = w.Item.Tags!;
            w.Item.Tags = null;
            return (() => tags.Add("detached"), None);
        },
        ["copy"] = w => (() => { _ = w.Item.Copy(); _ = w.Marker.Copy(); _ = w.Plane.Copy(); }, None),
        ["read and hash"] = w => (() =>
        {
            Assert.Same(w.Item, w.Doc.FindObject(1));
            Assert.Same(w.Marker, w.Doc.FindMarker(w.Marker.Name));
            Assert.Contains(w.Region, w.Doc.Regions.Values);
            Assert.Contains(w.Item, w.Region.Objects);
            Assert.Same(w.Item, w.Region.Objects.Find(item => item.Id == 1));
            _ = TileWorldHash.OfRegion(w.Region);
        }, None),
    };

    private static (Action, Change) ZeroLayer(ClockWorld world, Action trim)
    {
        world.Plane.Underlay = new TileLayer<ushort>(TileRegion.TileCount);
        return (() => { trim(); Assert.Null(world.Plane.Underlay); }, Trim());
    }
}
