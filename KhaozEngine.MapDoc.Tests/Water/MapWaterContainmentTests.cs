using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Identity;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Water;

public class MapWaterContainmentTests
{
    static MapWaterContainmentReport Check(MapDocument doc) => MapWaterContainment.Validate(CaveFixtures.View(doc), doc.Water!);

    [Fact]
    public void EmptyDomain_KeepsReleasedContainmentRefusalDetail()
    {
        var doc = WaterFixtures.OceanOverCaves();
        int ocean = doc.Water!.Bodies.FindIndex(b => b.Id == "ocean");
        var body = doc.Water.Bodies[ocean];
        doc.Water.Bodies[ocean] = body with { Domain = body.Domain with { Rects = [], Rings = [] } };
        var report = Check(doc);
        Assert.True(report.Complete);
        Assert.Equal("water body 'ocean': water domain: domain is empty.", Assert.Single(report.Errors));
    }

    [Fact]
    public void ContainmentFindings_AreOwnedReadOnlySnapshots()
    {
        var original = Assert.Single(Check(WaterFixtures.Broken("alias-cover")).Findings);
        var source = new[] { original };
        var report = new MapWaterContainmentReport(true, [original.Message]) { Findings = source };
        source[0] = original with { EntityId = "changed" };
        Assert.Equal(original, Assert.Single(report.Findings));
        if (report.Findings is IList<MapDocumentFinding> list)
            Assert.Throws<NotSupportedException>(() => list[0] = source[0]);
        Assert.Equal(original, Assert.Single(report.Findings));
    }

    [Fact]
    public void SharedFixtures_Validate()
    {
        MapWaterContainmentReport ocean = Check(WaterFixtures.OceanOverCaves());
        Assert.Equal((true, 0), (ocean.Complete, ocean.Errors.Count));
        MapWaterContainmentReport cave = Check(WaterFixtures.SeaConnectedCave(portalBottomY: -5f));
        Assert.Equal((true, 0), (cave.Complete, cave.Errors.Count));
    }

    // R2 lets a portal name an alias of a space as its endpoint, and connectivity follows the alias to its owner.
    [Theory]
    [InlineData("sea")]
    [InlineData("grotto")]
    [InlineData("sea,grotto")]
    public void PortalEndpointAliases_ConnectTheirOwners(string aliased)
    {
        MapWaterContainmentReport report = Check(WaterFixtures.SeaConnectedCaveThroughAliases(aliased.Split(',')));
        Assert.Equal((true, 0), (report.Complete, report.Errors.Count));
    }

    // The exact bottom 2 m - 2^-26 m is below the level while the rounded summary equals it, and a tie stays closed.
    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    public void WallPortal_ConnectsByItsExactBottom_NotTheRoundedSummary(int unitsFromLevel, bool connected)
    {
        MapDocument doc = WaterFixtures.FineSeaConnectedCave(2 * WaterFixtures.FineUnitsPerMetre + unitsFromLevel, surfaceY: 2f);
        var refs = WaterFixtures.SeaCaveRefs(doc);
        MapPortalFact fact = MapRelationApertures.Compile(CaveFixtures.View(doc), refs.Portal, refs.Grotto, refs.Sea, null);
        Assert.Equal(2f, fact.Summary.BottomY);
        Assert.Equal(Math.Sign(unitsFromLevel), Math.Sign(MapRelationApertures.BottomOf(fact).CompareTo(MapExactValue.FromSingle(2f))));
        MapWaterContainmentReport report = Check(doc);
        Assert.True(report.Complete);
        Assert.Equal(!connected, report.Errors.Any(e => e.Contains("water body 'ocean': covered spaces are not connected below its surface", StringComparison.Ordinal)));
        Assert.Equal(connected ? 0 : 1, report.Errors.Count);
    }

    [Fact]
    public void InvalidPortalChain_IsRefused_NotUnverified()
    {
        MapWaterContainmentReport report = Check(WaterFixtures.SeaConnectedCaveWithInvalidPortalChain());
        Assert.True(report.Complete);
        Assert.Contains(report.Errors, e => e.Contains("water body 'ocean': portal 'grotto-mouth' is invalid (invalid: chain 'grotto-mouth-bottom'", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Errors, e => e.Contains("unverified", StringComparison.Ordinal));
    }

    [Fact]
    public void SeaConnectedCave_IsOneBodyAcrossThePortal()
    {
        MapDocument doc = WaterFixtures.SeaConnectedCave(portalBottomY: -5f);
        MapWaterSample s = new MapWaterQuery(CaveFixtures.View(doc), doc.Water!).Sample(WaterFixtures.GrottoPoint(y: -1f));
        Assert.Equal((MapWaterStatus.Wet, "ocean", "grotto"), (s.Status, s.BodyId, s.SpaceId));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(null)]
    public void SeaConnectedCave_RefusesWhenTheConnectionIsDryOrAbsent(float? portalBottomY)
    {
        MapWaterContainmentReport report = Check(WaterFixtures.SeaConnectedCave(portalBottomY));
        Assert.True(report.Complete);
        var finding = Assert.Single(report.Findings);
        Assert.Equal(MapDocumentRefusal.WaterSpacesDisconnected, finding.Reason);
        Assert.Equal("ocean", finding.EntityId);
        Assert.Equal(new[] { "sea", "grotto" }, finding.SourceIds);
        Assert.Empty(Check(WaterFixtures.SeaConnectedCave(-5f)).Errors);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(null)]
    public void PreparedOccupiedBody_RetainsDisconnectedSpacesAndAcceptsAWetPortal(float? portalBottomY)
    {
        var doc = WaterFixtures.SeaConnectedCave(portalBottomY);
        string before = doc.Water!.Digest();
        var report = PreparedReport(doc);
        Assert.True(report.Complete);
        var finding = Assert.Single(report.Findings);
        Assert.Equal(MapDocumentRefusal.WaterSpacesDisconnected, finding.Reason);
        Assert.Equal("ocean", finding.EntityId);
        Assert.Equal(new[] { "sea", "grotto" }, finding.SourceIds);
        Assert.Equal(before, doc.Water.Digest());
        Assert.Empty(PreparedReport(WaterFixtures.SeaConnectedCave(-5f)).Errors);

        static MapWaterContainmentReport PreparedReport(MapDocument doc)
        {
            var view = CaveFixtures.View(doc);
            var body = Assert.Single(doc.Water!.Bodies);
            var domain = MapWaterDomain.Compile(body.Domain);
            var prepared = new MapWaterContainment.Prepared(MapExactValue.FromSingle(body.SurfaceY), domain, Empty,
                new MapWaterWorkBudget(), new HashSet<MapPatchKey>(),
                id => MapWaterOccupiedPieces.Of(view, id, domain.Min, domain.Max, new()));
            MapWaterConnectivity? graph = null;
            return MapWaterContainment.ValidateBody(view, body, prepared, ref graph);
        }
        static IReadOnlyList<MapWaterFootprintRect> Empty(string _, out bool complete)
        { complete = true; return []; }
    }

    // Scoped acquisition never follows a space's relation lists, so a view without the portal cannot prove the covered
    // spaces apart, whether the portal is listed on the covers or only on their aliases.
    [Theory]
    [InlineData("")]
    [InlineData("sea,grotto")]
    public void RelationOutsideTheView_IsUnverified_NotDisconnected(string aliased)
    {
        string[] owners = aliased.Split(',', StringSplitOptions.RemoveEmptyEntries);
        MapDocument doc = WaterFixtures.SeaConnectedCaveWithPortalOnRoof(owners);
        Assert.Equal((true, 0), (Check(doc).Complete, Check(doc).Errors.Count));
        var refs = WaterFixtures.SeaCaveRefs(doc);
        Assert.Equal("grotto-roof", refs.Portal.Anchor.SurfaceId);
        MapScopedSurfaces view = WaterFixtures.ViewWithUnloaded(doc, "grotto-roof");
        MapRecordRef[] spaces = new[] { refs.Sea, refs.Grotto }
            .Concat(owners.Select(o => o == "sea" ? refs.Sea : refs.Grotto).Select(r => new MapRecordRef(r.Id + "-alias", r.Anchor))).ToArray();
        Assert.True(WaterFixtures.RecordsAcquired(view, spaces));
        Assert.DoesNotContain(refs.Portal, view.Witness.Records);

        MapWaterContainmentReport report = MapWaterContainment.Validate(view, doc.Water!);
        Assert.False(report.Complete);
        Assert.Equal(new[] { "water body 'ocean': unverified (covered spaces not proven connected in this view)" }, report.Errors);
    }

    // Every body filters one graph built from the view's relations, so splitting the ocean into three bodies over the
    // same portal reads the portal and each distinct endpoint once, as one body does.
    [Fact]
    public void SeveralBodiesOverOnePortal_ShareOneGraph()
    {
        MapDocument doc = WaterFixtures.SeaConnectedCave(portalBottomY: -5f);
        MapScopedSurfaces view = CaveFixtures.View(doc);
        MapWaterContainmentReport one = MapWaterContainment.Validate(view, doc.Water!, out MapWaterConnectivityReads oneReads);
        MapWaterBodyDoc ocean = doc.Water!.Bodies.Single();
        MapWaterSet split = doc.Water.Clone();
        split.Bodies.Clear();
        for (int i = 0; i < 3; i++)
            split.Bodies.Add(ocean with { Id = $"ocean-{i}", Domain = ocean.Domain with { Rects = new[] { new MapWaterRect(4 * i, 0, 4 * i + 4, 4) } } });
        MapWaterContainmentReport three = MapWaterContainment.Validate(view, split, out MapWaterConnectivityReads threeReads);

        Assert.Equal((true, 0), (one.Complete, one.Errors.Count));
        Assert.Equal((true, 0), (three.Complete, three.Errors.Count));
        Assert.Equal(new MapWaterConnectivityReads(Relations: 1, Endpoints: 2) { Constructions = 1 }, oneReads);
        Assert.Equal(1, threeReads.Constructions);
        Assert.Equal(oneReads, threeReads);
    }

    [Theory]
    [Trait("Issue", "2439")]
    [InlineData(false)]
    [InlineData(true)]
    public void AperturesAndWaterWalkTheSourceOfBothPortalsOnce(bool water)
    {
        MapDocument doc = WaterFixtures.SeaConnectedCave(-10f);
        var refs = WaterFixtures.SeaCaveRefs(doc);
        var patch = doc.Surfaces.Patches[refs.Portal.Anchor];
        var portal = patch.Records.OfType<MapCavePortal>().Single();
        var chain = doc.Surfaces.Patches[portal.BandBottom.Anchor].Records.OfType<MapBoundaryChain>()
            .Single(record => record.Id == portal.BandBottom.Id);
        patch.Records[patch.Records.IndexOf(chain)] = chain with
        {
            Kind = MapChainKind.SurfaceEdge,
            SourcePatch = patch.Key,
            Vertices = chain.Vertices.Select(vertex => vertex with { HeightUnits = null }).ToArray(),
        };
        var second = portal with { Id = "second-mouth" };
        patch.Records.Add(second);
        var view = MapScopedSurfaces.CompleteView(doc.Surfaces);
        long before = MapBoundarySurface.ThreadPatchWalks;
        if (water)
        {
            var result = MapWaterContainment.Validate(view, doc.Water!);
            Assert.True(result.Complete);
            Assert.Empty(result.Findings);
        }
        else
        {
            var sources = new MapBoundarySources(view);
            sources.Plan<MapCavePortal>();
            foreach (var mouth in new[] { portal, second })
            {
                var aperture = MapRelationApertures.Compile(view, new(mouth.Id, patch.Key), mouth.FromSpace, mouth.ToSpace, null, sources);
                Assert.Equal(new MapExactValue(-10, 1), MapRelationApertures.BottomOf(aperture));
                sources.Finish(mouth);
            }
        }
        Assert.Equal(1, MapBoundarySurface.ThreadPatchWalks - before);
    }

    [Theory]
    [InlineData(-10f, true)]
    [InlineData(0f, false)]
    [InlineData(1f, false)]
    public void Sinkhole_ConnectsOnlyBelowTheSurface(float openingY, bool connected)
    {
        IReadOnlyList<string> errors = Check(WaterFixtures.SinkholeCave(openingY)).Errors;
        Assert.Equal(!connected, errors.Any(e => e.Contains("water body 'ocean': covered spaces are not connected below its surface", StringComparison.Ordinal)));
    }

    [Fact]
    public void Sinkhole_WithUnavailableOpening_IsUnverified()
    {
        MapDocument doc = WaterFixtures.SinkholeCave(-10f);
        MapScopedSurfaces view = WaterFixtures.ViewWithUnloaded(doc, "sinkhole-floor");
        var refs = WaterFixtures.SinkholeRefs(doc);
        Assert.True(WaterFixtures.RecordsAcquired(view, refs.Sea, refs.Sink, refs.SeaFootprint, refs.SinkFootprint, refs.Link));
        Assert.Contains(view.Witness.Unavailable, u => u.Key == refs.OpeningOwner && u.Status == MapPatchStatus.Unloaded);
        Assert.Throws<MapDocumentException>(() => MapRelationApertures.Compile(view, refs.Opening, refs.Sea, refs.Sink, refs.Link));
        MapWaterContainmentReport report = MapWaterContainment.Validate(view, doc.Water!);
        Assert.False(report.Complete);
        Assert.Contains(report.Errors, e => e.Contains("water body 'ocean': unverified", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("domain-off-footprint", MapDocumentRefusal.WaterNoSpaceFootprint)]
    [InlineData("missing-cover", MapDocumentRefusal.ReferenceMissing)]
    [InlineData("alias-cover", MapDocumentRefusal.WaterCoversAlias)]
    public void BadCovers_Refuse(string variant, MapDocumentRefusal reason)
    {
        var doc = WaterFixtures.Broken(variant);
        string before = doc.Water!.Digest();
        var finding = Assert.Single(Check(doc).Findings);
        Assert.Equal(reason, finding.Reason);
        Assert.Equal("ocean", finding.EntityId);
        if (variant == "missing-cover") Assert.Equal("nowhere", finding.RecordId);
        if (variant == "alias-cover") Assert.Equal("sea-alias", finding.RecordId);
        Assert.Equal(before, doc.Water.Digest());
        var valid = WaterFixtures.OceanOverCaves().Water!;
        int ocean = doc.Water.Bodies.FindIndex(b => b.Id == "ocean");
        doc.Water.Bodies[ocean] = valid.Bodies.Single(b => b.Id == "ocean");
        Assert.Empty(Check(doc).Errors);
    }

    [Fact]
    public void CoverOfWrongKind_ReportsItsRecordTypeAndAcceptsTheSpace()
    {
        var doc = WaterFixtures.OceanOverCaves();
        int ocean = doc.Water!.Bodies.FindIndex(b => b.Id == "ocean");
        var body = doc.Water.Bodies[ocean];
        var cover = body.Covers[0];
        var footprint = doc.Surfaces.Patches[cover.Anchor].Records.OfType<MapSpaceFootprint>().First();
        doc.Water.Bodies[ocean] = body with { Covers = [new(footprint.Id, cover.Anchor)] };
        string before = doc.Water.Digest();
        var finding = Assert.Single(Check(doc).Findings);
        Assert.Equal(MapDocumentRefusal.ReferenceKindMismatch, finding.Reason);
        Assert.Equal(footprint.Id, finding.RecordId);
        Assert.Equal(typeof(MapSpaceFootprint), finding.RecordType);
        Assert.Equal(typeof(MapSpaceDoc), finding.ExpectedRecordType);
        Assert.Equal(before, doc.Water.Digest());
        doc.Water.Bodies[ocean] = body;
        Assert.Empty(Check(doc).Errors);
    }

    [Fact]
    public void UnrepresentableLevel_RetainsItsBodyAndAcceptsAnExactLevel()
    {
        var doc = WaterFixtures.Broken("tiny-level");
        string before = doc.Water!.Digest();
        var finding = Assert.Single(Check(doc).Findings);
        Assert.Equal(MapDocumentRefusal.GeometryNotRepresentable, finding.Reason);
        Assert.Equal("ocean", finding.EntityId);
        Assert.Equal("SurfaceY", finding.FieldPath);
        Assert.Equal((double)1e-20f, finding.ActualNumber);
        Assert.Equal(before, doc.Water.Digest());
        int ocean = doc.Water.Bodies.FindIndex(b => b.Id == "ocean");
        doc.Water.Bodies[ocean] = doc.Water.Bodies[ocean] with { SurfaceY = 0 };
        Assert.Empty(Check(doc).Errors);
    }

    [Fact]
    public void CyclicPortalAlias_RetainsTheSpaceRefusalAndAcceptsTheOwner()
    {
        var doc = WaterFixtures.SeaConnectedCaveThroughAliases("sea");
        var anchor = doc.Surfaces.Patches.Values.Single(p => p.Records.Any(r => r.Id == "sea-alias"));
        int index = anchor.Records.FindIndex(r => r.Id == "sea-alias");
        var alias = (MapSpaceDoc)anchor.Records[index];
        anchor.Records[index] = alias with { AliasOf = new(alias.Id, anchor.Key) };
        var report = Check(doc);
        Assert.True(report.Complete);
        Assert.Equal(new[] { MapDocumentRefusal.SpaceAliasCycle, MapDocumentRefusal.WaterSpacesDisconnected },
            report.Findings.Select(f => f.Reason));
        var finding = report.Findings[0];
        Assert.Equal(MapDocumentRefusal.SpaceAliasCycle, finding.Reason);
        Assert.Equal(alias.Id, finding.SpaceId);
        Assert.Equal("ocean", finding.OwnerId);
        Assert.Equal(new MapRecordRef(alias.Id, anchor.Key), ((MapSpaceDoc)anchor.Records[index]).AliasOf);
        anchor.Records[index] = alias;
        Assert.Empty(Check(doc).Errors);
    }

    // A view built from the whole document lists every declared surface, so an anchor on an undeclared surface is absent.
    [Fact]
    public void CoverOnAnAbsentPatch_IsNotASpace()
    {
        MapWaterContainmentReport report = Check(WaterFixtures.Broken("absent-cover-patch"));
        Assert.True(report.Complete);
        Assert.Contains(report.Errors, e => e.Contains("water body 'ocean': cover 'nowhere' is not a space", StringComparison.Ordinal));
    }

    // A scoped view lists only the surfaces it captured, so a valid cover anchored outside its scope stays unverified.
    [Fact]
    public void CoverOutsideAScopedView_IsUnverified_NotAbsent()
    {
        MapDocument doc = WaterFixtures.PondsApart();
        Assert.True(CaveFixtures.View(doc).TryRecord(WaterFixtures.FarPond, out MapTopologyRecord? far, out _) && far is MapSpaceDoc);
        MapScopedSurfaces view = WaterFixtures.NearPondView(doc);
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.True(view.Witness.Complete);
        Assert.DoesNotContain(view.Surfaces, s => s.Id == WaterFixtures.FarPond.Anchor.SurfaceId);
        Assert.False(view.TryRecord(WaterFixtures.FarPond, out _, out MapPatchStatus status));
        Assert.Equal(MapPatchStatus.Unloaded, status);

        MapWaterContainmentReport report = MapWaterContainment.Validate(view, doc.Water!);
        Assert.False(report.Complete);
        Assert.DoesNotContain(report.Errors, e => e.Contains("is not a space", StringComparison.Ordinal));
        Assert.Contains(report.Errors, e => e.Contains("water body 'ponds': unverified (cover 'far' is Unloaded)", StringComparison.Ordinal));
    }

    // Connectivity reads only relation endpoints, so a far alias of an unavailable space with a portal to an uncovered
    // space neither unverifies a connected body nor turns a definite refusal into an unverified one.
    [Theory]
    [InlineData(-5f)]
    [InlineData(null)]
    public void StrayRelationsElsewhere_DoNotUnverifyConnectivity(float? portalBottomY)
    {
        MapDocument doc = WaterFixtures.WithStrayRelations(WaterFixtures.SeaConnectedCave(portalBottomY));
        MapScopedSurfaces view = CaveFixtures.View(doc);
        Assert.True(WaterFixtures.RecordsAcquired(view, WaterFixtures.StrayAlias, WaterFixtures.StrayPortal));
        Assert.False(view.TryRecord(WaterFixtures.StrayOwner, out _, out _));

        MapWaterContainmentReport report = MapWaterContainment.Validate(view, doc.Water!);
        Assert.True(report.Complete);
        Assert.Equal(portalBottomY is null ? new[] { "water body 'ocean': covered spaces are not connected below its surface" } : Array.Empty<string>(),
            report.Errors);
    }

    [Fact]
    public void Footprints_ReadOnlyTheSlotsTheWindowMeets()
    {
        MapDocument doc = WaterFixtures.PondWithFarFootprints();
        MapScopedSurfaces view = CaveFixtures.View(doc);
        var far = new MapPatchKey("far-floor", 10, 0);
        Assert.True(view.Witness.Complete);
        Assert.True(WaterFixtures.RecordsAcquired(view, new MapRecordRef("ghost-cells", far), new MapRecordRef("shallows-far-cells-10-0", far)));
        Assert.False(view.TryRecord(WaterFixtures.GhostSpace, out _, out _));

        MapWaterDomain domain = MapWaterDomain.Compile(doc.Water!.Bodies.Single().Domain);
        IReadOnlyList<MapWaterFootprintRect> rects = MapWaterFootprints.Of(view, "shallows", domain.Min, domain.Max,
            out bool complete, out int cellsInspected, out IReadOnlyList<MapPatchKey> patchesRead);
        Assert.True(complete);
        Assert.Equal(16, cellsInspected);
        Assert.Equal(new[] { new MapPatchKey("pond-floor", 0, 0) }, patchesRead);
        Assert.Equal(new[] { (0L, 0L, 4L, 4L) }, rects.Select(r => (r.CellMinX, r.CellMinZ, r.CellMaxX, r.CellMaxZ)));

        MapWaterContainmentReport report = MapWaterContainment.Validate(view, doc.Water!);
        Assert.Equal((true, 0), (report.Complete, report.Errors.Count));
    }

    [Fact]
    [Trait("Issue", "1659")]
    public void FullFootprintSlot_KeepsItsBoundsAndCellCharge()
    {
        const int metres = 512;
        MapScopedSurfaces view = CaveFixtures.View(WaterFixtures.OpenSea(metres));
        MapExactXz min = new(new(8, 1), new(-16, 1));
        MapExactXz max = new(new(16, 1), new(-8, 1));
        int slotCells = MapPatchKey.SlotCells * MapPatchKey.SlotCells;
        var fits = new MapWaterWorkMeter(new(MaxFootprintCells: slotCells));
        var rect = Assert.Single(MapWaterFootprints.Of(view, "open", min, max, out bool complete, out int inspected, out var read, fits));

        Assert.True(complete);
        Assert.Equal(new MapPatchKey("open-floor", 0, 0), Assert.Single(read));
        Assert.Equal((new MapExactXz(new(0, 1), new(-metres, 1)), new MapExactXz(new(metres, 1), new(0, 1))), (rect.Min, rect.Max));
        Assert.Equal(slotCells, inspected);
        Assert.Equal(slotCells, fits.Work.FootprintCells);

        var tight = new MapWaterWorkMeter(new(MaxFootprintCells: slotCells - 1));
        var error = Assert.Throws<MapWaterCapacityException>(() => MapWaterFootprints.Of(view, "open", min, max, out _, out _, out _, tight));
        Assert.Equal(new MapSceneCapacity(nameof(MapWaterCompileLimits.MaxFootprintCells), slotCells, slotCells - 1), error.Capacity);
    }

    [Fact]
    public void FullFootprintSlot_AtLowestRowPreservesTheSplitAfterTheFirstRow()
    {
        var rects = LowestSlotRectangles(new(1, 1)).ToArray();

        Assert.Collection(rects,
            first => Assert.Equal((long.MinValue, long.MinValue + 1), (first.CellMinZ, first.CellMaxZ)),
            rest => Assert.Equal((long.MinValue + 1, long.MinValue + MapPatchKey.SlotCells), (rest.CellMinZ, rest.CellMaxZ)));
    }

    [Fact]
    public void FullFootprintSlot_AtLowestRowRefusesAnUnrepresentableInternalBound()
    {
        // Both slot edges reduce by four. The internal edge after the first row cannot reduce.
        Assert.Throws<MapExactOverflowException>(() => LowestSlotRectangles(new(3, 4)).ToArray());
    }

    static IEnumerable<MapWaterFootprintRect> LowestSlotRectangles(MapRational unit)
    {
        var frame = MapLatticeFrame.ImportedMetreCentimetre with { CellUnitMetres = unit, RowDirection = MapRowDirection.PositiveZ };
        var key = new MapPatchKey("floor", 0, long.MinValue / MapPatchKey.SlotCells);
        var footprint = new MapSpaceFootprint("footprint", new("sea", key), key,
            Enumerable.Range(0, MapPatchKey.SlotCells * MapPatchKey.SlotCells).ToArray(),
            new(MapBoundKind.SupportFloor, key.SurfaceId, null), new(MapBoundKind.OpenTop, null, null));
        var rows = new MapWaterFootprintRows();
        rows.Add(footprint);
        return MapWaterFootprints.Merge("sea", frame, footprint.Lower, footprint.Upper, rows);
    }

    // The greedy row-run merge of TileWaterBodies.Rectangles, stated by its expected rectangles: rows in ascending Z,
    // each maximal X run extends the rectangle of the row before when its span is identical.
    [Fact]
    public void Footprints_MergeAcrossSlotsInANegativeZFrame()
    {
        MapScopedSurfaces view = CaveFixtures.View(WaterFixtures.SlotStraddlingSpace());
        var windowMin = new MapExactXz(new MapExactValue(60, 1), new MapExactValue(-68, 1));
        var windowMax = new MapExactXz(new MapExactValue(68, 1), new MapExactValue(-62, 1));
        IReadOnlyList<MapWaterFootprintRect> rects = MapWaterFootprints.Of(view, "straddle", windowMin, windowMax,
            out bool complete, out int cellsInspected, out IReadOnlyList<MapPatchKey> patchesRead);
        Assert.True(complete);
        Assert.Equal(44, cellsInspected);
        Assert.Equal(new[] { (0L, 0L), (1L, 0L), (0L, 1L), (1L, 1L) }.Select(s => new MapPatchKey("straddle-floor", s.Item1, s.Item2)).Order(),
            patchesRead);
        Assert.Equal(new[] { (60L, 62L, 68L, 66L), (60L, 66L, 64L, 68L), (66L, 66L, 68L, 68L) },
            rects.Select(r => (r.CellMinX, r.CellMinZ, r.CellMaxX, r.CellMaxZ)));
        Assert.Equal((new MapExactXz(new(60, 1), new(-66, 1)), new MapExactXz(new(68, 1), new(-62, 1))), (rects[0].Min, rects[0].Max));
        Assert.Equal((new MapExactXz(new(66, 1), new(-68, 1)), new MapExactXz(new(68, 1), new(-66, 1))), (rects[2].Min, rects[2].Max));
    }

    [Fact]
    public void IncompleteView_IsUnverified_NotValid()
    {
        MapWaterContainmentReport report = MapWaterContainment.Validate(WaterFixtures.ViewWithUnloaded(WaterFixtures.OceanOverCaves(), "lake-floor"),
            WaterFixtures.OceanOverCaves().Water!);
        Assert.False(report.Complete);
        Assert.Contains(report.Errors, e => e.Contains("water body 'cave-lake': unverified", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MaterialClosure_IsCheckedOnBothIdentityPaths(bool wrongKind)
    {
        MapDocument doc = WaterFixtures.OceanOverCaves();
        Assert.Equal(MapAuthoredIdentityV2.Compute(doc, WaterFixtures.Assets(), WaterFixtures.ResolveOptions()),
            MapAuthoredIdentityV2.Compute(WaterFixtures.StoredSource(doc), WaterFixtures.Assets(), WaterFixtures.ResolveOptions()));
        MapDocument bad = WaterFixtures.Broken("unknown-material");
        if (wrongKind)
        {
            int index = bad.Water!.Bodies.FindIndex(b => b.Id == "ocean");
            bad.Water.Bodies[index] = bad.Water.Bodies[index] with { RenderMaterial = "mesh" };
        }
        string badBefore = bad.Water!.Digest();
        var memory = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(bad, WaterFixtures.Assets(), WaterFixtures.ResolveOptions()));
        var stored = Assert.Throws<MapDocumentException>(() => MapAuthoredIdentityV2.Compute(WaterFixtures.StoredSource(bad), WaterFixtures.Assets(), WaterFixtures.ResolveOptions()));
        foreach (var refusal in new[] { memory, stored })
        {
            Assert.Equal(wrongKind ? MapDocumentRefusal.ReferenceKindMismatch : MapDocumentRefusal.ReferenceMissing, refusal.Reason);
            Assert.Equal("ocean", refusal.EntityId);
            Assert.Equal(wrongKind ? "mesh" : "no-such-material", refusal.ResourceId);
            Assert.Equal(MapResourceKind.Material, refusal.ExpectedResourceKind);
            Assert.Equal(wrongKind ? MapResourceKind.Mesh : (MapResourceKind?)null, refusal.ActualResourceKind);
        }

        Assert.Equal(badBefore, bad.Water.Digest());

        // Water enters the resolver-2 authored identity on both paths, so a level edit moves both tokens alike.
        MapDocument raised = WaterFixtures.OceanOverCaves();
        int ocean = raised.Water!.Bodies.FindIndex(b => b.Id == "ocean");
        raised.Water.Bodies[ocean] = raised.Water.Bodies[ocean] with { SurfaceY = 0.5f };
        string before = MapAuthoredIdentityV2.Compute(doc, WaterFixtures.Assets(), WaterFixtures.ResolveOptions());
        string after = MapAuthoredIdentityV2.Compute(raised, WaterFixtures.Assets(), WaterFixtures.ResolveOptions());
        Assert.NotEqual(before, after);
        Assert.Equal(after, MapAuthoredIdentityV2.Compute(WaterFixtures.StoredSource(raised), WaterFixtures.Assets(), WaterFixtures.ResolveOptions()));
        Assert.NotEqual(MapAuthoredIdentityV2.Compute(WaterFixtures.StoredSource(doc), WaterFixtures.Assets(), WaterFixtures.ResolveOptions()),
            MapAuthoredIdentityV2.Compute(WaterFixtures.StoredSource(raised), WaterFixtures.Assets(), WaterFixtures.ResolveOptions()));
    }
}
