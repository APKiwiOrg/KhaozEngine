using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

[Trait("Issue", "2439")]
public sealed class BoundarySourceMemoryTests
{
    [Fact]
    public void OverlappingSourceLifetimesKeepOnlyLocalCellVertices()
    {
        var set = Patches(6);
        var chains = set.Patches.Values.Select(patch =>
        {
            var chain = (MapBoundaryChain)patch.Records.Single();
            return (Reference: new MapRecordRef(chain.Id, patch.Key), Chain: chain);
        }).ToArray();
        var sources = new MapBoundarySources(MapScopedSurfaces.CompleteView(set));
        foreach (var (reference, chain) in chains)
            Assert.Equal(MapResolveStatus.Resolved, sources.Resolve(reference, chain).Status);

        Assert.Equal(0, sources.RetainedVerticesForTests);

        foreach (var (reference, chain) in chains.Reverse())
            Assert.Equal(MapResolveStatus.Resolved, sources.Resolve(reference, chain).Status);
    }

    [Fact]
    public void AShortDiagonalReadsOnlyItsIncidentCells()
    {
        var set = Patches(1);
        var patch = set.Patches.Values.Single();
        var sources = new MapBoundarySources(MapScopedSurfaces.CompleteView(set));
        var source = sources.Read(patch.Key, out _)!;
        var first = new MapExactXz(new(10, 1), new(10, 1));
        var last = new MapExactXz(new(11, 1), new(11, 1));

        var candidates = source.Along(first, last).ToArray();

        Assert.InRange(candidates.Length, 2, 80);
        Assert.Equal(new[] { MapLatticeAddress.Corner(10, 10), MapLatticeAddress.Corner(11, 11) },
            candidates.Where(row => MapSpaceGeometry.OnSegment(MapSpaceGeometry.Xz(row.Value), first, last))
                .Select(row => row.Key).Distinct().Order());
    }

    [Fact]
    public void PlanningLeavesDuplicateChainIdsToTopologyValidation()
    {
        var set = Patches(1);
        var patch = set.Patches.Values.Single();
        var chain = (MapBoundaryChain)patch.Records.Single();
        var reference = new MapRecordRef(chain.Id, patch.Key);
        patch.Records.Add(new MapWallStrip("wall", reference, reference, MapStripFacing.Front, 1));
        var view = MapScopedSurfaces.CompleteView(set);
        Assert.True(view.TryAcquiredPatch(patch.Key, out var acquired, out _));
        acquired!.Records.Add(chain with { });

        var finding = Assert.Single(MapSpaceCoverageValidator.ValidateFindings(view));

        Assert.Equal(MapDocumentRefusal.IdentityDuplicate, finding.Reason);
        Assert.Equal(reference.Id, finding.RecordId);
        Assert.Equal(reference.Anchor, finding.Patch);
    }

    static MapSurfaceSet Patches(int count)
    {
        var set = new MapSurfaceSet();
        for (int i = 0; i < count; i++)
        {
            string id = FormattableString.Invariant($"source-{i}");
            var key = new MapPatchKey(id, 0, 0);
            set.Refs.Add(new(id, new(new(1, 1), new(1, 100), MapRowDirection.PositiveZ, MapHeightDatum.WorldY0),
                MapSurfaceRole.SupportFloor, MapPresencePolicy.Native, null, null, ""));
            var patch = new MapSurfacePatch
            {
                Key = key, Width = 64, Depth = 64,
                Heights = new int[65 * 65],
                Cells = Enumerable.Repeat(new MapSurfaceCell(1, 0, MapOverlayCut.Full, 0, MapCellFlags.None, MapCellTopology.Auto), 64 * 64).ToArray(),
                Presence = Enumerable.Repeat(ulong.MaxValue, 64).ToArray()
            };
            patch.EdgeSubdivisions.Add(new(0, 0, MapCellEdge.South, 2));
            patch.Records.Add(new MapBoundaryChain(id + "-chain", MapChainKind.SurfaceEdge, key,
                [new(new(id, MapLatticeAddress.Create(1, 0, 2)), null), new(new(id, MapLatticeAddress.Corner(1, 0)), null)]));
            set.Patches.Add(key, patch);
        }
        return set;
    }
}
