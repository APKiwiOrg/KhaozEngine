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
        long chainsBefore = MapBoundaryGeometry.ThreadChainResolutions;
        long segmentsBefore = MapSpaceBoundaryCoverage.ThreadChainSegmentChecks;
        Assert.Empty(MapSpaceCoverageValidator.ValidateFindings(view));
        Assert.Equal(2, MapBoundarySurface.ThreadPatchWalks - before);
        Assert.Equal(2, MapBoundaryGeometry.ThreadChainResolutions - chainsBefore);
        Assert.Equal(lower.Vertices.Count - 1, MapSpaceBoundaryCoverage.ThreadChainSegmentChecks - segmentsBefore);
    }

    [Fact]
    public void EachSeamReportsItsOwnUnavailableSource()
    {
        var (source, seam) = BoundaryFixtures.CoarseFineSeam(2, true, 0);
        var set = new MapSurfaceSet();
        set.Refs.AddRange(source.Surfaces);
        var first = source.Patch(seam.First.Patch).Patch!;
        set.Patches.Add(first.Key, first);
        first.Records.Clear();
        first.Records.AddRange([seam with { Id = "seam-z" }, seam with { Id = "seam-a" }]);
        var view = MapScopedSurfaces.CompleteView(set);

        var sources = new MapBoundarySources(view);
        AssertSeam(Assert.Single(MapSeamValidator.ValidateFindings(seam with { Id = "seam-a" }, view, sources)), "seam-a");
        AssertSeam(Assert.Single(MapSeamValidator.ValidateFindings(seam with { Id = "seam-z" }, view, sources)), "seam-z");

        void AssertSeam(MapDocumentFinding finding, string id)
        {
            Assert.Equal(MapDocumentRefusal.PatchUnavailable, finding.Reason);
            Assert.Equal(id, finding.RecordId);
            Assert.Equal(seam.Second.Patch, finding.Patch);
            Assert.Equal("Second.Patch", finding.FieldPath);
        }
    }
}
