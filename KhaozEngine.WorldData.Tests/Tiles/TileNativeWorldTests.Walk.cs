using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileNativeWorldTests
{
    [NativeFact]
    public void IncrementalQuestionsMatchTheManagedWorldAndAFreshNativeTwin()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        RegionCoord[] keys = [Home, Far, new(4, 5)];
        var original = new TileWorldDocument { Id = "questions", PlaneCount = 2 };
        foreach (var key in keys) original.GetOrCreateRegion(key);
        original.SetMarker("from file", Home.OriginX, Home.OriginZ, 0);
        TileWorldFile.Save(original, files.Directory);
        var source = TileWorldSource.Open(files.Directory);
        var doc = source.Document;
        Assert.NotNull(source.EnsureLoaded(Home));
        Assert.NotNull(source.EnsureLoaded(Far));
        var native = TileNativeWorld.Of(doc);
        var catalogs = ReadCatalog("walk");
        try
        {
            var start = native.Ask(catalogs);
            using var held = start.Hold();
            var before = Region(in held, Home).Encode();
            var random = new Random(106);
            var history = new TileEditHistory();
            int edits = 0;
            int sequence = 0;
            for (int step = 0; step < 30; step++)
            {
                if (step == 0)
                {
                    doc.SetMarker("new index row", Home.OriginX + 2, Home.OriginZ + 2, 0);
                    TileWorldFile.Save(doc, files.Directory);
                    Assert.True(source.Unload(Home));
                }
                if (step == 1) Assert.NotNull(source.EnsureLoaded(Home));
                int count = random.Next(1, 6);
                for (int edit = 0; edit < count; edit++)
                {
                    sequence++;
                    RegionCoord key = keys[random.Next(keys.Length)];
                    TileRegion? region = doc.GetRegion(key);
                    switch (random.Next(10))
                    {
                        case 0 when region is not null:
                            doc.SetUnderlay(key.OriginX, key.OriginZ, 0, (ushort)sequence);
                            doc.SetCornerHeightCm(key.OriginX + 1, key.OriginZ + 1, 1, (short)sequence);
                            break;
                        case 1 when region is not null:
                            doc.AddObject("tree", key.OriginX, key.OriginZ + 1, 1, sequence % 4, ["object", sequence.ToString()]);
                            break;
                        case 2 when region is not null:
                            doc.SetMarker($"marker-{sequence}", key.OriginX + 1, key.OriginZ, 1, ["marker"]);
                            break;
                        case 3:
                            doc.DisplayName = $"question {sequence}";
                            catalogs.Material(1)!.Name = $"material {sequence}";
                            break;
                        case 4 when source.IsKnown(key) && region is null:
                            Assert.NotNull(source.EnsureLoaded(key));
                            break;
                        case 5 when region is not null:
                            TileWorldFile.Save(doc, files.Directory);
                            Assert.True(source.Unload(key));
                            break;
                        case 6:
                            if (doc.GetRegion(key) is null && !source.IsKnown(key)) doc.GetOrCreateRegion(key);
                            else doc.DeleteRegion(key);
                            break;
                        case 7:
                            history.Execute(doc, new SetClearanceCommand(doc, new($"mesh-{sequence}", cellSize: 0.25f)));
                            if (sequence % 2 == 0) Assert.True(history.Undo(doc));
                            if (history.CanRedo) Assert.True(history.Redo(doc));
                            edits++;
                            break;
                        case 8:
                            doc.SetFoliageLayer(new("grass", 0, 0, 0, 1, 1, 1, [1], sequence, 1, 1, 1, 0, [new("grass", 1)]));
                            break;
                        case 9:
                            doc.RemoveFoliageLayer("grass");
                            break;
                    }
                }
                CheckCurrentAndFresh(doc, native.Ask(catalogs), catalogs, files.Directory);
                Assert.Equal(before, Region(in held, Home).Encode());
            }
            Assert.True(edits > 0);
        }
        finally { native.End(); }
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoAnInterveningWriteAndRedoReachTheSameHiddenVersion(bool usesAllocator)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.GetOrCreateRegion(Far);
        var history = new TileEditHistory();
        var catalogs = TileWorldCatalogs.Greybox();
        ITileCommand command = usesAllocator
            ? new PlaceObjectCommand(catalogs, "tree", Home.OriginX, Home.OriginZ, 0, 0)
            : new SetTilesCommand(new(Home.OriginX, Home.OriginZ, 1, 1), 0, 7, null, null, null, null);
        var world = TileNativeWorld.Of(doc);
        try
        {
            history.Execute(doc, command);
            var initial = world.Ask();
            using var held = initial.Hold();
            Assert.True(history.Undo(doc));
            if (usesAllocator) doc.AddObject("tree", Far.OriginX, Far.OriginZ, 0, 0);
            else doc.SetUnderlay(Far.OriginX, Far.OriginZ, 0, 8);
            Assert.True(history.Redo(doc));
            var latest = world.Ask();
            if (usesAllocator)
            {
                Assert.Equal(1L, Assert.Single(ReadRegion(latest, Home).Objects).Id);
                Assert.Equal(2L, Assert.Single(ReadRegion(latest, Far).Objects).Id);
                Assert.Equal(doc.NextObjectId, Manifest(latest).Manifest.NextObjectId);
                Assert.Equal(2L, Manifest(in held).Manifest.NextObjectId);
            }
            else
            {
                Assert.Equal(7, ReadRegion(latest, Home).Plane(0).Underlay![0]);
                Assert.Equal(8, ReadRegion(latest, Far).Plane(0).Underlay![0]);
                Assert.Null(Region(in held, Far).Region.Plane(0).Underlay);
            }
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void ARegionCanChangeWhileBothNativeCopiesFollowTheWorld()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 3);
        var item = doc.AddObject("tree", Home.OriginX, Home.OriginZ, 0, 0);
        using var mirror = doc.StartNativeMirror();
        var world = TileNativeWorld.Of(doc);
        try
        {
            for (ushort i = 4; i <= 5; i++)
            {
                if (i == 4) _ = world.Ask();
                else { using var first = TileNativeMirror.Read(doc, null, TileReadScope.Full); }
                item.Tags = ["shared edit", i.ToString()];
                doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, i);
                using var legacy = TileNativeMirror.Read(doc, null, TileReadScope.Full);
                AssertRegion(doc.RequireRegion(Home.OriginX, Home.OriginZ), legacy.CopyRegion(Home));
                AssertRegion(doc.RequireRegion(Home.OriginX, Home.OriginZ), ReadRegion(world.Ask(), Home));
            }
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void LocalEditsKeepTheFarRegionBodyRevision()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.GetOrCreateRegion(Far);
        doc.SetUnderlay(Far.OriginX, Far.OriginZ, 0, 17);
        var world = TileNativeWorld.Of(doc);
        var catalogs = ReadCatalog("far");
        try
        {
            var start = world.Ask(catalogs);
            using var first = start.Hold();
            ulong revision = Region(in first, Far).Revision;
            Action[] edits =
            [
                () => doc.SetCornerHeightCm(Home.OriginX, Home.OriginZ, 0, 97),
                () => doc.DisplayName = "renamed",
                () => doc.AddObject("tree", Home.OriginX, Home.OriginZ, 0, 0),
                () => doc.NextObjectId += 10,
                () => doc.SetMarker("marker", Home.OriginX, Home.OriginZ, 0),
            ];
            foreach (var edit in edits)
            {
                edit();
                using var latest = world.Ask(catalogs).Hold();
                Assert.Equal(revision, Region(in latest, Far).Revision);
            }
        }
        finally { world.End(); }
    }

    private static void CheckCurrentAndFresh(TileWorldDocument doc, TileVersion version, TileWorldCatalogs catalogs, string directory)
    {
        using var current = version.Hold();
        Assert.Equal(doc.Now, version.At);
        var (manifest, loaded) = Manifest(in current);
        var header = TileManifestRows.Stage(doc, TileReadScope.Full);
        AssertManifest(header.Manifest, manifest);
        Assert.Equal(doc.Regions.Keys, manifest.Regions.Where((_, i) => loaded[i] == 1).Select(Coordinate));
        Assert.Equal(doc.UnloadedRegionHashes.OrderBy(row => row.Key.Rz).ThenBy(row => row.Key.Rx),
            manifest.Regions.Where((_, i) => loaded[i] == 0).Select(row => new KeyValuePair<RegionCoord, string>(Coordinate(row), row.Hash))
                .OrderBy(row => row.Key.Rz).ThenBy(row => row.Key.Rx));

        TileRegionRows[] bodies = [.. doc.Regions.Values.Select(r => TileRegionRows.Decode(TileRegionRows.Stage(r).Encode()))];
        var fresh = TileWorldSource.FromRows(directory, TileManifestRows.Decode(header.Encode()), bodies).Document;
        var twin = TileNativeWorld.Of(fresh);
        try
        {
            using var other = twin.Ask(catalogs).Hold();
            var (twinManifest, twinLoaded) = Manifest(in other);
            AssertManifest(manifest, twinManifest);
            Assert.Equal(loaded, twinLoaded);
            Assert.Equal(manifest.Regions.Select(r => (Coordinate(r), r.Hash)), twinManifest.Regions.Select(r => (Coordinate(r), r.Hash)));
            foreach (var region in doc.Regions.Values)
            {
                AssertRegion(region, Region(in current, region.Coord).Region);
                Assert.Equal(RegionFile(in other, region.Coord), RegionFile(in current, region.Coord));
                Assert.Equal(TileRegionFile.PreviewCanonical(region), RegionFile(in current, region.Coord));
            }
            Assert.Equal(TileWorldHash.OfWorld(fresh), WorldIdentity(in current, manifest, loaded));
            Assert.Equal(TileCatalogRows.Stage(catalogs)!.Encode(), Catalog(version).Encode());
        }
        finally { twin.End(); }
    }

    private static void AssertManifest(TileWorldManifest expected, TileWorldManifest actual)
    {
        Assert.Equal((expected.Id, expected.DisplayName, expected.NextObjectId), (actual.Id, actual.DisplayName, actual.NextObjectId));
        Assert.Equal((expected.TileSize, expected.PlaneCount, expected.PlaneHeight), (actual.TileSize, actual.PlaneCount, actual.PlaneHeight));
        Assert.Equal(expected.CatalogPaths, actual.CatalogPaths);
        Assert.Equal(Foliage(expected), Foliage(actual));
        Assert.Equal(JsonSerializer.Serialize(expected.Clearance), JsonSerializer.Serialize(actual.Clearance));
        Assert.Equal(JsonSerializer.Serialize(expected.Markers.OrderBy(row => row.Name, StringComparer.Ordinal)),
            JsonSerializer.Serialize(actual.Markers.OrderBy(row => row.Name, StringComparer.Ordinal)));

        static string Foliage(TileWorldManifest manifest) => JsonSerializer.Serialize(manifest.FoliageLayers?
            .Select(row => TileWorldFile.FoliageToDto(TileWorldFile.FoliageFromDto(row))));
    }

    private static RegionCoord Coordinate(TileWorldManifestRegion region) => new(region.Rx, region.Rz);

    private static void AssertRegion(TileRegion expected, TileRegion actual) =>
        Assert.Equal(TileRegionRows.Stage(expected).Encode(), TileRegionRows.Stage(actual).Encode());
}
