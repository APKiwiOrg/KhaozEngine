using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

[Trait("Issue", "2439")]
public sealed class BoundarySourceWalkTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void ValidationWalksEachSourceOnceAcrossSeamsAndWalls(int copies)
    {
        var (source, seam) = BoundaryFixtures.CoarseFineSeam(2, true, 0);
        var set = new MapSurfaceSet();
        set.Refs.AddRange(source.Surfaces);
        foreach (var patch in source.Witness.Present)
            set.Patches.Add(patch.Key, source.Patch(patch.Key).Patch!);
        var first = set.Patches[seam.First.Patch];
        first.Records.Clear();
        var lower = new MapBoundaryChain("lower", MapChainKind.SurfaceEdge, first.Key,
            seam.Pairs.Select(pair => new MapChainVertex(pair.First, null)).ToArray());
        var upper = new MapBoundaryChain("upper", MapChainKind.Authored, null,
            seam.Pairs.Select(pair => new MapChainVertex(pair.First, 1000)).ToArray());
        first.Records.AddRange([lower, upper]);
        for (int i = 0; i < copies; i++)
        {
            first.Records.Add(seam with { Id = FormattableString.Invariant($"seam-{i}") });
            first.Records.Add(new MapWallStrip(FormattableString.Invariant($"wall-{i}"), new(lower.Id, first.Key),
                new(upper.Id, first.Key), MapStripFacing.Front, 1));
        }
        var view = MapScopedSurfaces.CompleteView(set);

        long before = MapBoundarySurface.ThreadPatchWalks;
        long compared = MapSeamValidator.ThreadComparedVertices;
        long projected = MapSeamValidator.ThreadProjectedVertices;
        long chainsBefore = MapBoundaryGeometry.ThreadChainResolutions;
        long segmentsBefore = MapSpaceBoundaryCoverage.ThreadChainSegmentChecks;
        Assert.Empty(MapSpaceCoverageValidator.ValidateFindings(view));
        Assert.Equal(2, MapBoundarySurface.ThreadPatchWalks - before);
        Assert.Equal(2L * copies * seam.Pairs.Count, MapSeamValidator.ThreadComparedVertices - compared);
        Assert.Equal(projected, MapSeamValidator.ThreadProjectedVertices);
        Assert.Equal(2, MapBoundaryGeometry.ThreadChainResolutions - chainsBefore);
        Assert.Equal(lower.Vertices.Count - 1, MapSpaceBoundaryCoverage.ThreadChainSegmentChecks - segmentsBefore);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public void DividedSeamComparesItsPairsWithoutProjectingTheDeclaredLine(int subdivisions)
    {
        var (view, seam) = BoundaryFixtures.CoarseFineSeam(subdivisions, true, 0);
        long compared = MapSeamValidator.ThreadComparedVertices;
        long projected = MapBoundaryPatchSource.ThreadProjectedLineVertices;
        Assert.Empty(MapSeamValidator.ValidateFindings(seam, view));
        Assert.Equal(2L * seam.Pairs.Count, MapSeamValidator.ThreadComparedVertices - compared);
        Assert.Equal(projected, MapBoundaryPatchSource.ThreadProjectedLineVertices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EachSeamReportsItsOwnSourceFinding(bool invalid)
    {
        var (source, seam) = BoundaryFixtures.CoarseFineSeam(2, true, 0);
        var set = new MapSurfaceSet();
        set.Refs.AddRange(source.Surfaces);
        var first = source.Patch(seam.First.Patch).Patch!;
        set.Patches.Add(first.Key, first);
        if (invalid)
        {
            var second = source.Patch(seam.Second.Patch).Patch!;
            second.Cells[0] = second.Cells[0] with { Flags = MapCellFlags.NoDraw };
            set.Patches.Add(second.Key, second);
        }
        first.Records.Clear();
        first.Records.AddRange([seam with { Id = "seam-z" }, seam with { Id = "seam-a" }]);
        var view = MapScopedSurfaces.CompleteView(set);

        var sources = new MapBoundarySources(view);
        AssertSeam(Assert.Single(MapSeamValidator.ValidateFindings(seam with { Id = "seam-a" }, view, sources)), "seam-a");
        AssertSeam(Assert.Single(MapSeamValidator.ValidateFindings(seam with { Id = "seam-z" }, view, sources)), "seam-z");

        void AssertSeam(MapDocumentFinding finding, string id)
        {
            Assert.Equal(invalid ? MapDocumentRefusal.SurfaceNativeNoDrawUnsupported : MapDocumentRefusal.PatchUnavailable, finding.Reason);
            Assert.Equal(id, finding.RecordId);
            Assert.Equal(seam.Second.Patch, finding.Patch);
            Assert.Equal(invalid ? "Cells[0].Flags" : "Second.Patch", finding.FieldPath);
            if (invalid)
            {
                Assert.Equal(seam.Second.Patch.SurfaceId, finding.SurfaceId);
                var patch = set.Patches[seam.Second.Patch];
                Assert.Equal(patch.CellMinZ * MapPatchKey.SlotCells + patch.CellMinX, finding.SlotCell);
            }
        }
    }

    [Fact]
    public void SourcesAreReleasedAfterTheirLastPlannedSeam()
    {
        var (view, seam) = BoundaryFixtures.CoarseFineSeam(2, true, 0);
        var sources = new MapBoundarySources(view);
        var second = seam with { Id = "second" };
        sources.Plan(seam);
        sources.Plan(second);
        var chain = new MapBoundaryChain("kept-chain", MapChainKind.Authored, null,
            [new(seam.First.From, 0), new(seam.First.To, 0)]);
        var reference = new MapRecordRef(chain.Id, seam.First.Patch);
        var strip = new MapWallStrip("strip", reference, reference, MapStripFacing.Front, 1);
        sources.Plan(strip);
        Assert.Equal(MapResolveStatus.Resolved, sources.Resolve(reference, chain).Status);
        long pointBytes = (long)chain.Vertices.Count * System.Runtime.CompilerServices.Unsafe.SizeOf<MapExactPoint>();
        Assert.Equal(pointBytes, sources.RetainedChainPointBytes);
        long before = MapBoundarySurface.ThreadPatchWalks;

        Assert.Empty(MapSeamValidator.ValidateFindings(seam, view, sources));
        sources.Finish(seam);
        Assert.Empty(MapSeamValidator.ValidateFindings(second, view, sources));
        Assert.Equal(2, MapBoundarySurface.ThreadPatchWalks - before);
        sources.Finish(second);
        Assert.Equal(pointBytes, sources.RetainedChainPointBytes);
        sources.Finish(strip);
        Assert.Equal(0, sources.RetainedChainPointBytes);

        Assert.NotNull(sources.Read(seam.First.Patch, out _));
        Assert.Equal(3, MapBoundarySurface.ThreadPatchWalks - before);
    }
}
