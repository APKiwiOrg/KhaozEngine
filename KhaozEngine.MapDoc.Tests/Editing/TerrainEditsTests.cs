using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.MapDoc.Storage;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class TerrainEditsTests
{
    static MapTerrainEditResult Prepare(MapSurfaceSet set, MapTerrainEdit edit) => MapTerrainEdits.Prepare(set, edit);
    static MapReplaceTopology Remove(MapPatchKey key) => new(Array.Empty<MapSurfacePatch>(), new[] { key }, Array.Empty<MapSurfaceRef>(), Array.Empty<string>());

    [Fact]
    [Trait("Issue", "2439")]
    public void TerrainEditWalksTheSourcesOfBothSeamsOnce()
    {
        var (set, coarse) = BoundaryFixtures.TwoSeamsOnSameSources();
        int height = coarse.Heights[0] + 1;
        long before = MapBoundaryPatchSource.ThreadSourceChecks;
        var updated = Prepare(set, new MapSetCornerHeights(coarse.Key, 0, 0, 1, 1, [height]));
        Assert.Equal(height, updated.Candidate.Patches[coarse.Key].Heights[0]);
        Assert.Equal(2, MapBoundaryPatchSource.ThreadSourceChecks - before);
    }

    [Theory, InlineData(1, 1), InlineData(2, 0)]
    public void Smooth_KeepsJ21Semantics(int iterations, int expected)
    {
        MapSurfaceSet bump = TerrainEditFixtures.Bump();
        var digest = TerrainEditFixtures.Digest(bump);
        MapSurfacePatch p = Prepare(bump, new MapSmoothCorners(TerrainEditFixtures.BumpKey, 2, 2, 1, 1, iterations)).Candidate.Patches[TerrainEditFixtures.BumpKey];
        Assert.Equal(expected, p.Height(2, 2));                           // 9/9 = 1, then 1/9 rounds to 0
        Assert.All(TerrainEditFixtures.Ring(2, 2), c => Assert.Equal(0, p.Height(c.X, c.Z)));
        Assert.Equal(digest, TerrainEditFixtures.Digest(bump));
    }
    [Theory, InlineData(0, false), InlineData(65, false), InlineData(16, true), InlineData(17, true), InlineData(64, true)]
    public void Smooth_AcceptsOneToSixtyFourPasses(int iterations, bool ok)
    {
        var edit = new MapSmoothCorners(TerrainEditFixtures.BumpKey, 2, 2, 1, 1, iterations);
        if (ok) Assert.NotNull(Prepare(TerrainEditFixtures.Bump(), edit));
        else Assert.Throws<ArgumentOutOfRangeException>(() => Prepare(TerrainEditFixtures.Bump(), edit));
    }
    [Fact]
    public void Smooth_RefusesAMissingHalo()
    {
        var set = TerrainEditFixtures.Bump();
        var before = TerrainEditFixtures.Digest(set);
        var error = Assert.Throws<MapDocumentException>(() => Prepare(set, new MapSmoothCorners(TerrainEditFixtures.BumpKey, 0, 0, 1, 1, 1)));
        Assert.Equal(MapDocumentRefusal.TerrainSmoothingHaloUnavailable, error.Reason);
        Assert.Equal(TerrainEditFixtures.BumpKey, error.Patch);
        Assert.Equal(MapLatticeAddress.Corner(-1, -1), error.Address);
        Assert.Equal(before, TerrainEditFixtures.Digest(set));
        // For the control, smooth an interior corner whose entire halo is already captured.
        Assert.NotNull(Prepare(set, new MapSmoothCorners(TerrainEditFixtures.BumpKey, 1, 1, 1, 1, 1)));
    }
    [Theory, InlineData("heights", MapNativeInvalidation.Terrain | MapNativeInvalidation.Physics | MapNativeInvalidation.Nav | MapNativeInvalidation.Residency),
     InlineData("ids", MapNativeInvalidation.Terrain | MapNativeInvalidation.Material),
     InlineData("cut", MapNativeInvalidation.Terrain | MapNativeInvalidation.Physics | MapNativeInvalidation.Nav | MapNativeInvalidation.Material | MapNativeInvalidation.Residency)]
    public void Effects_InvalidationFlagsMatchTheEditKind(string kind, MapNativeInvalidation expected)
        => Assert.Equal(expected, Prepare(TerrainEditFixtures.Bump(), TerrainEditFixtures.Edit(kind)).Effects.Invalidates);
    [Fact]
    public void CornerOwner_AddingALowerKeyPatchKeepsTheOwner_DeletingRequiresReassignment()
    {
        MapSurfaceSet set = SurfaceStorageFixtures.ThreeSurfaces().Surfaces;
        MapTerrainEditResult added = Prepare(set, new MapReplaceTopology(new[] { TerrainEditFixtures.GroundBelowSlot() }, Array.Empty<MapPatchKey>(), Array.Empty<MapSurfaceRef>(), Array.Empty<string>()));
        Assert.Contains(new MapCornerDependency(4, 4, new MapVertexOwner(new("ground", 0, 0), MapLatticeAddress.Corner(64, 0))),
            added.Candidate.Patches[new("ground", 0, -1)].CornerDependencies);
        Assert.Throws<MapDocumentException>(() => Prepare(added.Candidate, Remove(new("ground", 0, 0))));
        MapTerrainEditResult done = Prepare(added.Candidate, new MapCompositeEdit(new MapTerrainEdit[] { TerrainEditFixtures.ReassignGroundColumn(added.Candidate), Remove(new("ground", 0, 0)) }));
        MapScopedSurfaces view = MapScopedSurfaces.CompleteView(done.Candidate);
        Assert.All(done.Candidate.Patches.Values, p => Assert.Empty(MapSeamValidator.ValidateCornerDependencies(p, view)));
        Assert.Contains(done.Effects.DigestChanges, c => c.Key.Contains("ground"));
    }
    [Fact]
    public void RemovingAnAnchorPatchRequiresReanchoringEveryReferrer()
    {
        MapSurfaceSet set = TerrainEditFixtures.WithFarAnchors();
        var farWest = new MapPatchKey("far", -300, 0);
        var farEast = new MapPatchKey("far", 300, 0);
        var before = TerrainEditFixtures.Digest(set);
        var error = Assert.Throws<MapDocumentException>(() => Prepare(set, Remove(farWest)));
        Assert.Equal(MapDocumentRefusal.TerrainAnchorStillInUse, error.Reason);
        Assert.Equal(farWest, error.Patch);
        Assert.Equal("far-chain", error.RecordId);
        Assert.Equal(before, TerrainEditFixtures.Digest(set));
        MapTerrainEditResult r = Prepare(set, new MapCompositeEdit(new MapTerrainEdit[] { new MapReanchorRecords(new[] { new MapRecordAnchorMove("far-chain", farWest, farEast) }), Remove(farWest) }));
        Assert.Equal(new MapRecordRef("far-chain", farEast), r.Candidate.AllRecords().OfType<MapWallStrip>().Single(w => w.Id == "far-wall").UpperChain);
        Assert.Empty(MapTopologyReferenceValidator.Validate(r.Candidate.Refs, r.Candidate.Patches.Values));
        Assert.True(r.Effects.Invalidates.HasFlag(MapNativeInvalidation.Residency));
    }
    [Theory]
    [InlineData("hall")]
    [InlineData("hall,hall-ring")]
    [InlineData("hall-ring,hall")]
    public void AMovedRoomTakesItsRing_AndTheRoomsInsideItNameItsNewPatch(string listed)
    {
        MapRecordRef before = new("hall", WindowGroundFixtures.Far), after = new("hall", WindowGroundFixtures.Next);
        MapSurfaceSet set = WindowGroundFixtures.Named(WindowGroundFixtures.Row(2),
            [.. WindowGroundFixtures.Room("hall", 1280), .. WindowGroundFixtures.Room("closet", 1280, parent: before)]);
        MapSurfaceSet moved = Prepare(set, new MapReanchorRecords([.. listed.Split(',').Select(id => new MapRecordAnchorMove(id, before.Anchor, after.Anchor))])).Candidate;
        Assert.Equal(["hall", "hall-ring"], moved.Patches[after.Anchor].Records.Where(r => r is MapSpaceDoc or MapPrismDomain).Select(r => r.Id).Order());
        var rings = moved.AllRecords().OfType<MapPrismDomain>().ToDictionary(p => p.Id);
        Assert.Equal(after, rings["hall-ring"].Space);
        Assert.Equal(after, rings["closet-ring"].Parent);
        Assert.Equal(after, moved.AllRecords().OfType<MapSpaceDoc>().Single(s => s.Id == "closet").Parent);
    }
    /// <summary>The ring goes alone, or to another patch than its room.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARingThatLeavesItsRoom_IsRefused(bool withRoom)
    {
        MapPatchKey far = WindowGroundFixtures.Far, next = WindowGroundFixtures.Next, near = WindowGroundFixtures.Near;
        MapSurfaceSet set = WindowGroundFixtures.Named(WindowGroundFixtures.Row(2), WindowGroundFixtures.Room("hall", 1280));
        MapRecordAnchorMove[] moves = withRoom ? [new("hall", far, next), new("hall-ring", far, near)] : [new("hall-ring", far, next)];
        var error = Assert.Throws<MapDocumentException>(() => Prepare(set, new MapReanchorRecords(moves)));
        var findings = error.Findings!;
        Assert.All(findings, f => Assert.Equal((MapDocumentRefusal.SpacePrismPatchMismatch, "hall"), (f.Reason, f.SpaceId)));
        var ring = Assert.Single(findings, f => f.RecordId == "hall-ring");
        Assert.Equal((withRoom ? near : next, withRoom ? next : far), (ring.Patch!.Value, ring.ExpectedPatch!.Value));
        Assert.Equal(withRoom ? next : far, Assert.Single(findings, f => f.RecordId is null).Patch);
    }
    /// <summary>Only the end of an edit counts, so its steps may part the two for a while, also around a step that looks at the whole map.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARingAndItsRoom_MayMoveInTwoSteps(bool withAConversion)
    {
        MapPatchKey far = WindowGroundFixtures.Far, next = WindowGroundFixtures.Next;
        MapSurfaceSet set = WindowGroundFixtures.Named(WindowGroundFixtures.Row(2), WindowGroundFixtures.Room("hall", 1280));
        var conversion = new MapFinePatchRequest("ground", [new(20, 0, 21, 1)], 2, "fine", AcceptAuthoredDifferences: true);
        MapReanchorRecords ring = new([new("hall-ring", far, next)]), room = new([new("hall", far, next)]);
        var moved = Prepare(set, new MapCompositeEdit(withAConversion ? [ring, new MapConvertFinePatch(conversion), room] : [ring, room])).Candidate;
        Assert.Equal(new("hall", next), Assert.Single(moved.Patches[next].Records.OfType<MapPrismDomain>()).Space);
        Assert.Equal(withAConversion, moved.Refs.Any(s => s.Id == "fine"));
        Assert.Equal(MapDocumentRefusal.SpacePrismPatchMismatch,
            Assert.Throws<MapDocumentException>(() => MapFinePatchConversion.Convert(WindowGroundFixtures.Parted(), conversion)).Reason);
    }
    [Fact]
    public void RecordDigest_IsTheEnvelopeDigestEditEffectsReport()
    {
        MapSurfaceSet set = TerrainEditFixtures.WithFarAnchors();
        var farWest = new MapPatchKey("far", -300, 0);
        var farEast = new MapPatchKey("far", 300, 0);
        MapBoundaryChain chain = set.Patches[farWest].Records.OfType<MapBoundaryChain>().Single(c => c.Id == "far-chain");
        // The one-cell envelope holding only the record, the form record digests have always taken.
        var envelope = new MapSurfacePatch { Key = farWest, Width = 1, Depth = 1, Heights = new int[4], Cells = new MapSurfaceCell[1], Presence = new[] { 1UL } };
        envelope.Records.Add(chain);
        Assert.Equal(MapSurfaceSemantics.PatchDigest(envelope), MapSurfaceSemantics.RecordDigest(farWest, chain));
        MapTerrainEditResult r = Prepare(set, new MapReanchorRecords(new[] { new MapRecordAnchorMove("far-chain", farWest, farEast) }));
        MapDigestChange change = Assert.Single(r.Effects.DigestChanges, c => c.Key == "record/far-chain");
        Assert.Equal(MapSurfaceSemantics.RecordDigest(farWest, chain), change.Before);
        Assert.Equal(MapSurfaceSemantics.RecordDigest(farEast, chain), change.After);
    }
}
