using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class MapOccupiedPartitionRefusalTests
{
    [Theory]
    [InlineData("cycle", MapDocumentRefusal.SpacePrismParentCycle)]
    [InlineData("kind", MapDocumentRefusal.ReferenceKindMismatch)]
    [InlineData("parent", MapDocumentRefusal.SpacePrismParentMismatch)]
    public void PrismAncestry_ReportsTheFailedRuleOnPointAndWidePaths(string defect, MapDocumentRefusal reason)
    {
        var set = Scene(2);
        MapSurfacePatch patch = set.Patches.Values.Single();
        int room = patch.Records.FindIndex(r => r.Id == "room-0");
        int prismIndex = patch.Records.FindIndex(r => r is MapPrismDomain p && p.Space.Id == "room-0");
        var originalRoom = (MapSpaceDoc)patch.Records[room];
        var originalPrism = (MapPrismDomain)patch.Records[prismIndex];
        if (defect == "cycle")
        {
            var parent = new MapRecordRef("room-1", patch.Key);
            patch.Records[room] = originalRoom with { Parent = parent };
            patch.Records[prismIndex] = originalPrism with { Parent = parent };
        }
        else if (defect == "kind") patch.Records[room] = originalRoom with { Kind = MapSpaceKind.Exterior };
        else patch.Records[prismIndex] = originalPrism with { Parent = new("room-1", patch.Key) };
        MapScopedSurfaces view = View(set);
        MapPrismDomain[] prisms = MapSpaceGeometry.Records(view).OfType<MapPrismDomain>().ToArray();
        MapDocumentException error = Assert.Throws<MapDocumentException>(() => MapOccupiedPartitions.At(view, Outside, [], prisms));
        Assert.Equal(reason, error.Reason);
        Assert.Equal(defect == "cycle" ? "prism-01" : "prism-02", error.RecordId);
        Assert.Equal(defect == "cycle" ? "room-1" : "room-0", error.SpaceId);
        Assert.Equal(defect == "cycle" ? "room-0" : defect == "kind" ? "exterior" : "room-1", error.RelatedRecordId);
        MapOccupiedPartitionResult wide = Build(view);
        Assert.Empty(wide.Pieces);
        Assert.Equal(reason, wide.Finding!.Reason);
        Assert.Equal(error.RecordId, wide.Finding.RecordId);
        Assert.Same(wide.Finding, wide.Narrow().Finding);

        patch.Records[room] = originalRoom;
        patch.Records[prismIndex] = originalPrism;
        MapScopedSurfaces repaired = View(set);
        Assert.Empty(MapOccupiedPartitions.At(repaired, Outside, [], MapSpaceGeometry.Records(repaired).OfType<MapPrismDomain>().ToArray()));
        Assert.Equal(MapRefinementStatus.Complete, Build(repaired).Status);
    }

    [Fact]
    public void PrismDepth_ReportsTheReachedDepthAndAcceptsTheLastAllowedAncestor()
    {
        int limit = View(Scene(0)).Scope.Limits.MaxRecordDepth;
        var view = View(Scene(limit + 2));
        MapDocumentException error = Assert.Throws<MapDocumentException>(() => MapOccupiedPartitions.At(view, Outside, [],
            MapSpaceGeometry.Records(view).OfType<MapPrismDomain>().ToArray()));
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, error.Reason);
        Assert.Equal("MaxRecordDepth", error.Budget);
        Assert.Equal(limit + 1, error.ActualCount);
        Assert.Equal(limit, error.Limit);
        Assert.NotNull(error.RecordId);
        MapOccupiedPartitionResult wide = Build(view);
        Assert.Empty(wide.Pieces);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, wide.Finding!.Reason);
        Assert.Equal("MaxRecordDepth", wide.Finding.Budget);
        Assert.Equal(limit + 1, wide.Finding.ActualCount);

        var repaired = View(Scene(limit + 1));
        Assert.Empty(MapOccupiedPartitions.At(repaired, Outside, [], MapSpaceGeometry.Records(repaired).OfType<MapPrismDomain>().ToArray()));
        Assert.Equal(MapRefinementStatus.Complete, Build(repaired).Status);
    }

    [Theory]
    [InlineData(8, "lower-tie")]
    [InlineData(16, "lower-tie")]
    [InlineData(2, "space")]
    [InlineData(2, "lower-bound")]
    [InlineData(2, "upper-bound")]
    [InlineData(2, "slope")]
    [InlineData(2, "upper-tie")]
    [InlineData(2, "above-upper")]
    [InlineData(2, "triangle")]
    public void CoincidentFootprintsShareRefinementButKeepAllOccupiedPieces(int footprints, string variant)
    {
        var set = Scene(1);
        var patch = set.Patches.Values.Single();
        var first = patch.Records.OfType<MapSpaceFootprint>().Single();
        var alternate = first with { Id = "alternate" };
        switch (variant)
        {
            case "space":
                patch.Records.Add(new MapSpaceDoc("other", MapSpaceKind.Exterior, null, null, [], [], [], []));
                alternate = alternate with { Space = new("other", patch.Key) };
                break;
            case "lower-bound":
                AddBound("other-floor", MapSurfaceRole.SupportFloor, 0);
                alternate = alternate with { Lower = new(MapBoundKind.SupportFloor, "other-floor", null) };
                break;
            case "upper-bound":
                AddBound("other-ceiling", MapSurfaceRole.Ceiling, 60);
                alternate = alternate with { Upper = new(MapBoundKind.Ceiling, "other-ceiling", null) };
                break;
            case "slope":
                new[] { -20, 30, -20, 30 }.CopyTo(patch.Heights, 0);
                break;
            case "upper-tie":
                Array.Fill(patch.Heights, 100);
                break;
            case "above-upper":
                Array.Fill(patch.Heights, 120);
                break;
            case "triangle":
                var prism = patch.Records.OfType<MapPrismDomain>().Single();
                var corners = new[] { MapLatticeAddress.Corner(0, 0), MapLatticeAddress.Corner(1, 0), MapLatticeAddress.Corner(0, 1) };
                patch.Records[patch.Records.IndexOf(prism)] = prism with { Footprint = new(prism.Footprint.Frame, [], [new(corners)]) };
                break;
        }
        for (int i = 1; i < footprints - 1; i++) patch.Records.Add(first with { Id = $"copy-{i}" });
        patch.Records.Add(alternate);
        var view = View(set);
        long before = MapOccupiedFootprintCells.ThreadRefinements;
        long shared = MapOccupiedFloorShare.ThreadSharedPieces;
        var result = Build(view);
        Assert.Equal(MapRefinementStatus.Complete, result.Status);
        if (variant == "lower-tie")
        {
            Assert.Equal(2 * footprints, result.Pieces.Count(piece => piece.SpaceId == "exterior"));
            Assert.Equal(2 * footprints, result.Pieces.Count(piece => piece.SpaceId == "room-0"));
            Assert.Equal(1, MapOccupiedFootprintCells.ThreadRefinements - before);
            Assert.Equal(2L * footprints, MapOccupiedFloorShare.ThreadSharedPieces - shared);
        }

        var min = new MapExactXz(new(0, 1), new(0, 1));
        var max = new MapExactXz(new(1, 1), new(1, 1));
        var measured = MapOccupiedPartitions.BuildWide(view, min, max, new(), false, meter: new(new()));
        var carved = MapOccupiedPartitions.BuildWide(view, min, max, new(), true);
        Assert.Equal(MapRefinementStatus.Complete, measured.Status);
        Assert.Equal(MapRefinementStatus.Complete, carved.Status);
        AssertPieces(measured.Pieces, result.Pieces);
        AssertPieces(carved.Pieces.Where(p => p.SpaceId == "room-0").ToArray(),
            result.Pieces.Where(p => p.SpaceId == "room-0").ToArray());

        if (variant == "upper-tie")
            Assert.Contains(MapPrismCoverage.ValidateFindings(view, new()), finding =>
                finding.Reason == MapDocumentRefusal.SpacePrismParentSeparationInvalid && finding.RecordId == "prism-01");

        void AddBound(string id, MapSurfaceRole role, int height)
        {
            var surface = MixedResolutionFixtures.Surface(id, 1, role);
            var bound = MixedResolutionFixtures.Patch(new(id, 0, 0), 1, 1, (_, _) => height);
            set.Refs.Add(surface);
            set.Patches.Add(bound.Key, bound);
        }
    }

    static void AssertPieces(IReadOnlyList<MapOccupiedPiece> expected, IReadOnlyList<MapOccupiedPiece> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (first, second) in expected.Zip(actual))
        {
            Assert.Equal(first.SpaceId, second.SpaceId);
            Assert.Equal(first.FragmentId, second.FragmentId);
            Assert.Equal(first.AuthoredParent, second.AuthoredParent);
            Assert.Equal(first.LowerBoundary, second.LowerBoundary);
            Assert.Equal(first.UpperBoundary, second.UpperBoundary);
            Assert.Equal(first.LowerPlane, second.LowerPlane);
            Assert.Equal(first.UpperPlane, second.UpperPlane);
            Assert.Equal(first.Polygon, second.Polygon);
            Assert.Equal(first.Path, second.Path);
            Assert.Equal(first.LowerFaces, second.LowerFaces);
            Assert.Equal(first.UpperFaces, second.UpperFaces);
        }
    }

    [Fact]
    public void WidePartition_ReportsTheWindowRoomLimit()
    {
        var result = Build(View(Scene(257)));
        Assert.Equal(MapRefinementStatus.CapacityExceeded, result.Status);
        Assert.Empty(result.Pieces);
        var finding = Assert.IsType<MapDocumentFinding>(result.Finding);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, finding.Reason);
        Assert.Equal("MaxMembershipRooms", finding.Budget);
        Assert.Equal(257, finding.ActualCount);
        Assert.Equal(256, finding.Limit);
    }

    [Fact]
    public void MissingParentFootprint_NamesThePrismAndItsAuthoredParent()
    {
        var view = View(Scene(1));
        MapPrismDomain prism = MapSpaceGeometry.Records(view).OfType<MapPrismDomain>().Single();
        var inside = new MapExactXz(new(0, 1), new(0, 1));
        MapDocumentException error = Assert.Throws<MapDocumentException>(() => MapOccupiedPartitions.At(view, inside, [], [prism]));
        Assert.Equal(MapDocumentRefusal.SpacePrismParentFootprintMissing, error.Reason);
        Assert.Equal(prism.Id, error.RecordId);
        Assert.Equal("room-0", error.SpaceId);
        Assert.Equal("exterior", error.RelatedRecordId);
        var parent = new MapSpaceBoundsPart("exterior", "exterior", new(0, 1), null, "floor", "open-top", false);
        Assert.NotEmpty(MapOccupiedPartitions.At(view, inside, [parent], [prism]));
    }

    [Fact]
    public void MissingOccupiedSpace_NamesTheRequestedChild()
    {
        var view = View(Scene(1));
        MapDocumentException error = Assert.Throws<MapDocumentException>(() => MapOccupiedPartitions.Ancestor(view, "exterior", "missing"));
        Assert.Equal(MapDocumentRefusal.ReferenceMissing, error.Reason);
        Assert.Equal("missing", error.SpaceId);
        Assert.True(MapOccupiedPartitions.Ancestor(view, "exterior", "room-0"));
    }

    [Fact]
    public void MissingCanonicalBound_RetainsTheOwningFootprintAndSpace()
    {
        var set = Scene(0);
        MapSurfacePatch patch = set.Patches.Values.Single();
        patch.SetPresent(0, 0, false);
        var result = Build(View(set));
        Assert.Empty(result.Pieces);
        Assert.Equal(MapDocumentRefusal.PatchUnavailable, result.Finding!.Reason);
        Assert.Equal("footprint", result.Finding.RecordId);
        Assert.Equal("exterior", result.Finding.SpaceId);
        Assert.Equal(patch.Key, result.Finding.Patch);
        Assert.Equal("Lower", result.Finding.FieldPath);
        patch.SetPresent(0, 0, true);
        Assert.Equal(MapRefinementStatus.Complete, Build(View(set)).Status);
    }

    [Theory]
    [InlineData("faces", 4)]
    [InlineData("vertices", 12)]
    public void OccupiedPieceBudget_ReportsTheBranchAndAcceptsItsBoundary(string budget, int accepted)
    {
        var view = View(Scene(1));
        var limits = budget == "faces" ? new MapRefinementLimits(MaxRefinementFaces: accepted - 1) : new(MaxRefinementVertices: accepted - 1);
        var result = Build(view, limits);
        Assert.Empty(result.Pieces);
        Assert.Equal(MapDocumentRefusal.WorkCapacityExceeded, result.Finding!.Reason);
        Assert.Equal(budget == "faces" ? "MaxRefinementFaces" : "MaxRefinementVertices", result.Finding.Budget);
        Assert.Equal(accepted, result.Finding.ActualCount);
        Assert.Equal(accepted - 1, result.Finding.Limit);
        var error = Assert.Throws<MapDocumentException>(() => MapOccupiedPartitions.Build(view,
            new(new(0, 1), new(0, 1)), new(new(1, 1), new(1, 1)), limits, false));
        Assert.Equal(result.Finding.Reason, error.Reason);
        Assert.Equal(result.Finding.Budget, error.Budget);
        Assert.Equal(result.Finding.Limit, error.Limit);
        Assert.Equal(result.Finding.ActualCount, error.ActualCount);
        Assert.Equal(MapRefinementStatus.Complete, Build(view, budget == "faces" ? limits with { MaxRefinementFaces = accepted }
            : limits with { MaxRefinementVertices = accepted }).Status);
    }

    internal static MapSurfaceSet Scene(int rooms)
    {
        var set = new MapSurfaceSet();
        var surface = MixedResolutionFixtures.Surface("floor", 1, MapSurfaceRole.SupportFloor);
        var patch = MixedResolutionFixtures.Patch(new("floor", 0, 0), 1, 1, (_, _) => 0);
        set.Refs.Add(surface);
        set.Patches.Add(patch.Key, patch);
        patch.Records.Add(new MapSpaceDoc("exterior", MapSpaceKind.Exterior, null, null, [], [], [], []));
        patch.Records.Add(new MapSpaceFootprint("footprint", new("exterior", patch.Key), patch.Key, [0],
            new(MapBoundKind.SupportFloor, surface.Id, null), new(MapBoundKind.OpenTop, null, null)));
        for (int i = 0; i < rooms; i++)
        {
            var parent = new MapRecordRef(i == 0 ? "exterior" : "room-" + (i - 1), patch.Key);
            var space = new MapRecordRef("room-" + i, patch.Key);
            patch.Records.Add(new MapSpaceDoc(space.Id, MapSpaceKind.Room, parent, null, [], [], [], []));
            // Deepest first in canonical prism order so recursive parent admission reaches the depth boundary.
            patch.Records.Add(new MapPrismDomain("prism-" + (rooms - i).ToString("D2"), 1, space, parent, "", "storey",
                new(surface.Frame, [new(0, 0, 1, 1)], []), 0, 1));
        }
        return set;
    }

    internal static MapScopedSurfaces View(MapSurfaceSet set, MapQueryLimits? limits = null) => MapScopedSurfaces.CompleteEffective(new(set,
        new Dictionary<string, MapEffectiveTransform>(), new string('a', 64), [new(1, "storey", "Storey", null)]), limits);
    static MapExactXz Outside => new(new(100, 1), new(100, 1));
    static MapOccupiedPartitionResult Build(MapScopedSurfaces view, MapRefinementLimits? limits = null) =>
        MapOccupiedPartitions.BuildWide(view, new(new(0, 1), new(0, 1)), new(new(1, 1), new(1, 1)), limits ?? new(), false);
}
