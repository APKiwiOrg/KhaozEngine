using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

[CollectionDefinition("AllocSensitive", DisableParallelization = true)]
public sealed class AllocSensitiveCollection;

[Collection("AllocSensitive")]
public sealed class TileLiveProjectionTests
{
    private static readonly TileReadScope HeightOnly = new([default], Layers: 1, Plane: 0);

    public static IEnumerable<object[]> Steps() => LiveOracle.Cases().Select(c => new object[] { c.Step });

    [Theory]
    [MemberData(nameof(Steps))]
    public void ProjectionMatchesFrozenRows(uint step)
    {
        var command = LiveOracle.Cases().Single(c => c.Step == step);
        TileOracleTests.CheckFixture(command);
        ReplayLive(command);
    }

    internal static TileRowFrame ReplayLive(TileCommand command)
    {
        uint step = command.Step;
        var doc = new TileWorldDocument { PlaneCount = 1 };
        TileWorldCatalogs? catalog = null;
        TileReadScope scope = TileReadScope.Full;
        if (step == 7002) catalog = EditedCatalog();
        if (step is >= 7003 and <= 7009)
        {
            TileRegion body = doc.GetOrCreateRegion(default);
            if (step is 7003 or 7004)
            {
                body.Objects.Add(new() { Id = 7, ArchetypeId = "z", Rotation = step == 7003 ? 5 : 1 });
                body.Objects.Add(new() { Id = 7, ArchetypeId = "a", Rotation = -1, Tags = [] });
            }
            if (step is 7005 or 7006 or 7007)
            {
                scope = HeightOnly;
                if (step != 7006)
                {
                    var heights = new short[TileRegion.TileCount];
                    if (step == 7005) heights[0] = 37;
                    body.Planes[0].Heights = heights;
                }
                body.Markers.Add(null!);
            }
            if (step == 7008)
            {
                body.Planes[0].Heights = [1];
                body.Planes[0].Settings = new byte[TileRegion.TileCount + 1];
                body.Planes[0].OverlayShape = [];
            }
            if (step == 7009) { body.Objects.Add(null!); body.Markers.Add(null!); }
        }
        if (step == 7010)
        {
            doc.TileSize = -0f;
            doc.UnloadedRegionHashes.Add(new(3, -1), "AbC");
            doc.UnloadedRegionHashes.Add(new(2, 0), null!);
            doc.SetClearance(new("root"));
            doc.SetClearance(null);
        }
        var image = TileLiveImage.Capture(doc, catalog, scope);
        Assert.Equal(TileLiveIssue.None, image.Issue);
        var expected = TileRowCodec.Encode(TileOracleRunner.Evaluate(command));
        byte[] observed;
        if (step is 7001 or 7010)
        {
            observed = image.Header.ToArray();
            Assert.Equal(expected, TileManifestRows.Decode(expected).Encode());
        }
        else if (step == 7002)
        {
            var rows = TileCatalogRows.Decode(image.Catalog);
            Assert.Equal(9, Assert.Single(rows.Materials).Key);
            Assert.Equal(2, rows.Materials[0].Value.Id);
            observed = rows.Encode();
        }
        else
        {
            var region = image.Regions[0];
            var decoded = TileRegionRows.Decode(region.Rows);
            if (step == 7005)
            {
                Assert.Equal(37, decoded.Region.Planes[0].Heights![0]);
                Assert.False(decoded.MarkersCovered);
                Assert.False(region.CanonicalValid);
                Assert.True(region.Canonical.IsEmpty);
                Assert.Null(Assert.Single(doc.GetRegion(default)!.Markers));
            }
            observed = region.Rows.ToArray();
            Assert.Equal(expected, decoded.Encode());
            string? canonical = LiveOracle.Canonical(step);
            Assert.Equal(canonical is not null, region.CanonicalValid);
            Assert.Equal(canonical, region.CanonicalValid ? Encoding.UTF8.GetString(region.Canonical) : null);
            Assert.True(doc.GetRegion(default)!.Dirty);
            if (step == 7008) Assert.NotNull(doc.GetRegion(default)!.Planes[0].Settings);
        }
        Assert.True(image.Matches(doc, catalog, scope));
        return TileOracleTests.AssertEncoded(command, observed);
    }

    private static TileWorldCatalogs EditedCatalog()
    {
        var catalog = TileWorldCatalogs.LoadJson("""
            {"materials":[{"id":9,"name":"soil","color":"#ffffff"}],
             "archetypes":[{"id":"oak","name":"tree","meshRef":"tree.glb"}]}
            """, "label");
        var material = catalog.Materials[9];
        material.Id = 2;
        material.Feather = new() { WidthMetres = -0f };
        var tree = catalog.Archetypes["oak"];
        tree.Id = "ash";
        tree.YawOffsetDegrees = BitConverter.UInt32BitsToSingle(0x7fc00123);
        tree.Tags = [];
        tree.WalkSurfaces = [null!];
        tree.CollisionBoxes = [];
        return catalog;
    }

    [Fact]
    public void RepeatedSparseKeysCaptureOnceInFirstSeenOrderAndMatchWithoutAllocation()
    {
        var doc = new TileWorldDocument();
        var missing = new RegionCoord(2, 1);
        var present = new RegionCoord(-1, 0);
        doc.GetOrCreateRegion(present).Planes[0].Heights = [37];
        var distinct = HeightOnly with { Keys = [missing, present] };
        var repeated = HeightOnly with { Keys = [missing, present, present, missing] };
        Assert.True(TileLiveImage.Capture(doc, null, distinct).Matches(doc, null, repeated));

        var image = TileLiveImage.Capture(doc, null, repeated);
        Assert.Equal(2, image.Regions.Length);
        Assert.Equal(missing, image.Regions[0].Coord);
        Assert.False(image.Regions[0].Present);
        Assert.Equal(present, image.Regions[1].Coord);
        Assert.True(image.Regions[1].Present);
        Assert.True(image.Matches(doc, null, distinct));
        bool matched = false;
        void Compare() => matched = image.Matches(doc, null, repeated);
        Compare();
        Assert.True(matched);
        AllocationMeasurement.NoPerCallAllocation("repeated sparse keys", Compare);
        Assert.True(matched);
    }

    [Fact]
    public void ScopedMatchReadsOnlyCoveredFieldsAndFreezesReplacedArrays()
    {
        var doc = new TileWorldDocument();
        var region = doc.GetOrCreateRegion(default);
        region.Planes[0].Heights = [10];
        region.Planes[1] = null!;
        region.Markers.Add(null!);
        var image = TileLiveImage.Capture(doc, null, HeightOnly);
        var full = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        Assert.Equal(TileLiveIssue.NullPlane, full.Issue);
        Assert.False(image.Matches(doc, null, TileReadScope.Full));
        region.Planes[0].Underlay = [1];
        region.Planes[0].Heights = [10];
        doc.GetOrCreateRegion(new(1, 2));
        Assert.True(image.Matches(doc, null, HeightOnly));
        region.Planes[0].Heights![0] = 11;
        Assert.False(image.Matches(doc, null, HeightOnly));
        Assert.Equal(10, TileRegionRows.Decode(image.Regions[0].Rows).Region.Planes[0].Heights![0]);
    }

    [Fact]
    public void EqualCanonicalBytesCannotHideRawTurnsTagsOrChangedLookupValues()
    {
        var doc = new TileWorldDocument();
        var catalog = EditedCatalog();
        var region = doc.GetOrCreateRegion(default);
        region.Objects.Add(new() { Rotation = 5 });
        var before = TileLiveImage.Capture(doc, catalog, TileReadScope.Full);
        region.Objects[0].Rotation = 1;
        var after = TileLiveImage.Capture(doc, catalog, TileReadScope.Full);
        Assert.True(before.Regions[0].Canonical.SequenceEqual(after.Regions[0].Canonical));
        Assert.False(before.Matches(doc, catalog, TileReadScope.Full));
        region.Objects[0].Rotation = 5;
        region.Objects[0].Tags = [];
        Assert.False(before.Matches(doc, catalog, TileReadScope.Full));
        region.Objects[0].Tags = null;
        Assert.False(before.Matches(doc, EditedCatalog(), TileReadScope.Full));
        catalog.Materials[9].Feather!.WidthMetres = 0;
        Assert.False(before.Matches(doc, catalog, TileReadScope.Full));
        catalog.Materials[9].Feather!.WidthMetres = -0f;
        Assert.True(before.Matches(doc, catalog, TileReadScope.Full));
        catalog.Archetypes["oak"].YawOffsetDegrees = BitConverter.UInt32BitsToSingle(0x7fc00124);
        Assert.False(before.Matches(doc, catalog, TileReadScope.Full));
    }

    [NativeFact]
    public void WarmComparisonIncludingSteepCatalogAndNestedValuesAllocatesNothing()
    {
        string file = Path.Combine(TileOracleRunner.FixtureRoot, "format1", "catalog-a.json");
        var catalog = TileWorldCatalogs.Load([file]);
        var doc = new TileWorldDocument();
        doc.SetClearance(new("root", rules: [new("rule", ["a"], ["b"], 0)]));
        doc.SetFoliageLayer(new("grass", 0, 0, 0, 1, 1, 1, [2], 1, 1, 1, 1, 0, [new("B", 1)]));
        doc.UnloadedRegionHashes.Add(new(1, 0), "AbC");
        var body = doc.GetOrCreateRegion(default);
        body.Planes[0].Heights = [1];
        body.Markers.Add(new() { Name = "name", Tags = ["b"] });
        body.Objects.Add(new() { Id = 7, Tags = ["a"] });
        var image = TileLiveImage.Capture(doc, catalog, TileReadScope.Full);
        var entries = TileCatalogRows.Decode(image.Catalog);
        Assert.Equal(new ushort[] { 9, 2 }, entries.Materials.Select(row => row.Key));
        Assert.All(entries.Materials, row => { Assert.True(row.IsFile); Assert.Equal(file, row.SourceName); });
        Assert.All(entries.Archetypes, row => { Assert.True(row.IsFile); Assert.Equal(file, row.SourceName); });
        bool matched = false;
        void Compare() => matched = image.Matches(doc, catalog, TileReadScope.Full) && image.Matches(doc, catalog, HeightOnly);
        Compare();
        Assert.True(matched);
        AllocationMeasurement.NoPerCallAllocation("warm live footprint", Compare);
        Assert.True(matched);
        catalog.Archetypes["É樹"].CollisionBoxes![0].MaxZ++;
        Assert.False(image.Matches(doc, catalog, TileReadScope.Full));
        Assert.True(image.Matches(doc, catalog, HeightOnly));
    }

    [Fact]
    public void ResidentEnumerationAndOrdinalSpellingSurviveEqualValues()
    {
        var doc = new TileWorldDocument { DisplayName = "\ud800" };
        var a = doc.GetOrCreateRegion(new(2, 0));
        var b = doc.GetOrCreateRegion(default);
        var image = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        Assert.Equal(a.Coord, image.Regions[0].Coord);
        Assert.Equal(b.Coord, image.Regions[1].Coord);
        doc.DisplayName = "\ufffd";
        Assert.False(image.Matches(doc, null, TileReadScope.Full));
        doc.DisplayName = "\ud800";
        Assert.True(image.Matches(doc, null, TileReadScope.Full));
        Assert.True(doc.RemoveRegion(a.Coord));
        Assert.True(doc.RemoveRegion(b.Coord));
        doc.GetOrCreateRegion(a.Coord);
        doc.GetOrCreateRegion(b.Coord);
        Assert.Equal(b.Coord, doc.Regions.First().Key);
        Assert.False(image.Matches(doc, null, TileReadScope.Full));
        Assert.True(image.Matches(doc, null, HeightOnly));
    }

    [Fact]
    public void AbsentResidentsAndMetadataClearsDifferFromOmissions()
    {
        var doc = new TileWorldDocument();
        var missing = TileLiveImage.Capture(doc, null, HeightOnly);
        Assert.False(missing.Regions[0].Present);
        Assert.True(missing.Header.IsEmpty);
        Assert.Equal(TileBlockAction.Keep, missing.CatalogAction);
        doc.GetOrCreateRegion(default);
        Assert.False(missing.Matches(doc, null, HeightOnly));
        doc.SetClearance(new("root"));
        var full = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        Assert.Equal(TileBlockAction.Clear, full.CatalogAction);
        doc.SetClearance(null);
        Assert.False(full.Matches(doc, null, TileReadScope.Full));
        var partial = TileLiveImage.Capture(doc, null, HeightOnly with { Header = true });
        Assert.Equal(TileBlockAction.Keep, TileManifestRows.Decode(partial.Header).Clearance);
        var cleared = TileLiveImage.Capture(doc, null, TileReadScope.Full);
        Assert.Equal(TileBlockAction.Clear, TileManifestRows.Decode(cleared.Header).Clearance);
    }
}
