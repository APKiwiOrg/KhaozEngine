using System;
using System.Linq;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Foliage;

public sealed class MapFoliagePreparedMembershipTests
{
    [Theory]
    [MemberData(nameof(MapFoliageReferenceTests.Cases), MemberType = typeof(MapFoliageReferenceTests))]
    public void AdmittedRooms_MatchThePointKernelThroughNativeGeneration(string name)
    {
        var (polygonsSaved, evicted) = MapFoliagePreparedAnswers.CompareAdmitted(MapFoliageReferenceCases.All[name]());
        if (name == "nested-and-adjoining-rooms")
        {
            Assert.True(polygonsSaved > 0);
            Assert.True(evicted);
        }
    }

    [Theory]
    [InlineData("nested-and-adjoining-rooms")]
    [InlineData("room-wall-line")]
    [InlineData("room-over-a-chunk-border")]
    [InlineData("room-past-its-parent-beside")]
    [InlineData("portal-line-of-a-room")]
    [InlineData("turned-room")]
    public void PreparedRooms_MatchEveryDecisionAndSample(string name) =>
        MapFoliagePreparedAnswers.Compare(MapFoliageReferenceCases.All[name](),
            new() { EveryPrismForTests = true });

    [Fact]
    public void PreparedRooms_PublicPointQueryAgreesIncludingFragment()
    {
        var (view, prepared, bounds) = Prepare(MapFoliageReferenceCases.All["nested-and-adjoining-rooms"]());
        var exact = new MapSpaceMembership(view);
        Verify(Point(2.5f, 2, 2.5f), "closet");
        Verify(Point(5.5f, 2, 2.5f), "store");
        Verify(Point(5f, 2, 2.5f), "store");
        Verify(Point(6.5f, 2, 6.5f), "outside");

        void Verify(MapExactPoint point, string room)
        {
            var expected = exact.Query(MapEffectiveGeometry.Presentation(view, point));
            var actual = prepared.Membership.QueryExact(point, bounds, [], out _);
            Assert.Equal((MapMembershipStatus.Resolved, room), (expected.Status, expected.SpaceId));
            Assert.Equal((expected.Status, expected.SpaceId, expected.ExactPoint, expected.LowerCompatibility),
                (actual.Status, actual.SpaceId, actual.ExactPoint, actual.LowerCompatibility));
            Assert.Equal(expected.DomainKeys, actual.DomainKeys);
            Assert.Equal(expected.ParentSpaceIds, actual.ParentSpaceIds);
            Assert.NotNull(expected.Fragment);
            Assert.Equal(expected.Fragment, actual.Fragment);
        }
    }

    [Fact]
    public void PreparedRooms_AnUnvisitedMalformedPolygonCannotRefuseAPortal()
    {
        var (view, prepared, bounds) = Prepare(MapFoliageReferenceCases.PortalWithRoom(), view =>
        {
            var reference = view.Witness.Records.Single(r => r.Id == "side-room-prism");
            var records = view.FactsForTests.OwnedPatch(reference.Anchor)!.Records;
            var prism = records.OfType<MapPrismDomain>().Single(p => p.Id == reference.Id);
            records[records.IndexOf(prism)] = prism with { Footprint = prism.Footprint with { Rects = [new(0, 0, 0, 1)] } };
        });
        var exact = new MapSpaceMembership(view);
        var portal = Point(3f, 8.5f, 3f);
        var beyond = Point(3f, 8.5f, 3.25f);
        var observed = new MapFoliageEvaluationWork();
        using var observation = observed.ObserveForTests();
        Assert.Equal(MapMembershipStatus.Resolved, Query(portal).Status);
        Assert.Equal(0, observed.PolygonCompiles);
        var failure = Query(beyond);
        Assert.Equal(MapMembershipStatus.MissingGeometry, failure.Status);
        Assert.Equal(1, observed.PolygonCompiles);
        Assert.Equal(failure.Status, Query(beyond).Status);
        Assert.Equal(MapMembershipStatus.Resolved, Query(portal).Status);
        Assert.Equal(1, observed.PolygonCompiles);
        Assert.Equal(exact.QueryExact(beyond).Status, failure.Status);
        Assert.Equal(exact.QueryExact(portal).Fragment, Query(portal).Fragment);

        MapMembershipResult Query(MapExactPoint point) => prepared.Membership.QueryExact(point, bounds, [], out _);
    }

    [Fact]
    public void SuppliedColumn_ReusesRoomGeometryAndPreservesItsFragments()
    {
        var (view, prepared, bounds) = Prepare(MapFoliageReferenceCases.All["nested-and-adjoining-rooms"]());
        var point = Point(2.5f, 2, 2.5f);
        var exact = new MapSpaceMembership(view);
        var framed = MapEffectiveGeometry.Presentation(view, point);
        var baseline = exact.Column(framed, point, bounds, out var expected);
        Assert.Equal(MapMembershipStatus.Resolved, baseline.Status);
        Assert.NotEmpty(expected);
        var observed = new MapFoliageEvaluationWork();
        using var observation = observed.ObserveForTests();
        Verify();
        int first = observed.PolygonCompiles;
        Assert.True(first > 0);
        Verify();
        Assert.Equal(first, observed.PolygonCompiles);

        void Verify()
        {
            Assert.Equal(baseline.Status, prepared.Membership.Column(framed, point, bounds, out var actual).Status);
            Assert.Equal(expected.Select(Identity), actual.Select(Identity));
        }

        static object Identity(MapSpaceBoundsPart p) => new { p.SpaceId, p.Owner, p.Lower, p.Upper, p.Portal, p.Fragment };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2291")]
    public void SupportAndRoomWork_StaysBoundedAtBothDensities(bool roomBound)
    {
        var sparse = Run(0.5f);
        var dense = Run(0.25f);
        Assert.True(dense.AskedPoints > sparse.AskedPoints);
        Assert.Equal(sparse.Neighbours.Count, dense.Neighbours.Count);
        Assert.Equal(sparse.PolygonCompiles, dense.PolygonCompiles);

        MapFoliageEvaluationWork Run(float spacing)
        {
            var plants = MapFoliageReferenceCases.WorkCase(spacing, roomBound);
            int rooms = plants.World.Document.Surfaces.Patches.Values.SelectMany(p => p.Records).OfType<MapPrismDomain>().Count();
            var observed = new MapFoliageEvaluationWork();
            using var scope = observed.ObserveForTests();
            var result = MapFoliageDistribution.Query(plants.Capture(), plants.Layer, plants.Area);
            Assert.Equal(MapFoliageStatus.Complete, result.Status);
            Assert.NotEmpty(result.Batches.SelectMany(batch => batch.Samples));
            Assert.NotEmpty(observed.Neighbours);
            Assert.InRange(observed.Selections, 1, observed.AskedPoints + observed.Neighbours.Count);
            Assert.InRange(observed.PolygonCompiles, 1, rooms);
            return observed;
        }
    }

    [Fact]
    public void ChargedRoomStore_OnlyServesTheViewThatOwnsItsMembership()
    {
        var (view, support, _) = Prepare(MapFoliageReferenceCases.All["nested-and-adjoining-rooms"]());
        var (other, otherSupport, _) = Prepare(MapFoliageReferenceCases.All["room-wall-line"]());
        using var active = new MapSceneAdmission(new()).Enter();
        using var store = MapPreparedFoliageMembership.Begin();
        var membership = store!.Get(view, support.Records);
        Assert.NotNull(membership);
        Assert.Null(store.Get(other, otherSupport.Records));
        Assert.Same(membership, store.Get(view, support.Records));
    }

    [Fact]
    public void RequiredWorkspace_ReclaimsChargedRoomGeometry()
    {
        var (view, _, bounds) = Prepare(MapFoliageReferenceCases.All["nested-and-adjoining-rooms"]());
        var admission = new MapSceneAdmission(new());
        using var active = admission.Enter();
        using var window = admission.LimitPreparation(128 * 1024);
        using var store = MapPreparedFoliageMembership.Begin();
        var prepared = new MapPreparedSupport(view, store: store);
        var observed = new MapFoliageEvaluationWork();
        using var observation = observed.ObserveForTests();

        var point = Point(2.5f, 2, 2.5f);
        Assert.Equal(MapMembershipStatus.Resolved, prepared.Membership.QueryExact(point, bounds, [], out _).Status);
        Assert.True(admission.WorkspaceBytes > 0);
        long required = admission.RemainingPreparedBytes;
        using (var scratch = admission.Workspace())
        {
            scratch.Reserve(required);
            Assert.Equal(required, admission.WorkspaceBytes);
        }
        Assert.Equal(0, admission.WorkspaceBytes);
        int compiled = observed.PolygonCompiles;
        Assert.Equal(MapMembershipStatus.Resolved, prepared.Membership.QueryExact(point, bounds, [], out _).Status);
        Assert.True(observed.PolygonCompiles > compiled);
        Assert.Equal(0, admission.WorkspaceBytes);
    }

    [Fact]
    public void BoundaryHash_ReclaimsRoomStoreDuringTheQuery()
    {
        var (view, _, bounds) = Prepare(MapFoliageReferenceCases.WorkCase(0.5f, roomBound: false));
        var point = Point(2.5f, 2, 2.5f);
        var cold = Query(false);
        var warm = Query(true);
        Assert.Equal((MapMembershipStatus.Resolved, "room"), (cold.Result.Status, cold.Result.SpaceId));
        Assert.Equal((cold.Result.Status, cold.Result.SpaceId, cold.Result.ExactPoint, cold.Result.Fragment),
            (warm.Result.Status, warm.Result.SpaceId, warm.Result.ExactPoint, warm.Result.Fragment));
        Assert.Equal(cold.Result.ParentSpaceIds, warm.Result.ParentSpaceIds);
        Assert.Equal(cold.Result.DomainKeys, warm.Result.DomainKeys);
        Assert.Equal(0, warm.Rooms.Initialized);
        Assert.Equal(0, warm.Rooms.Slots);
        Assert.Equal((cold.Demand, cold.AtHash, cold.After), (warm.Demand, warm.AtHash, warm.After));
        Assert.Equal((8192L, 128 * 1024L, 0L), (warm.Demand, warm.AtHash, warm.After));

        (MapMembershipResult Result, (int Slots, int Initialized) Rooms, long Demand, long AtHash, long After) Query(bool reuse)
        {
            const long limit = 128 * 1024, hashBytes = 8192;
            var admission = new MapSceneAdmission(new(MaxPreparedBytes: limit));
            using var active = admission.Enter();
            using var scratch = admission.Workspace();
            scratch.Reserve(limit - hashBytes);
            using var store = reuse ? MapPreparedFoliageMembership.Begin() : null;
            var support = new MapPreparedSupport(view, reuseMembership: reuse, store: store);
            var membership = store?.Get(view, support.Records);
            if (reuse)
            {
                Assert.NotNull(membership);
                Assert.Equal((1, 0), membership.RoomStateForTests);
                Assert.True(admission.WorkspaceBytes > scratch.Bytes);
            }

            long demand = 0, atHash = 0;
            admission.AllocationAdmitted = bytes =>
            {
                demand = bytes;
                atHash = admission.WorkspaceBytes;
                admission.AllocationAdmitted = null;
                scratch.Dispose();
            };
            MapMembershipResult result = support.Membership.QueryExact(point, bounds, [], out _);
            if (reuse) Assert.Null(store!.Get(view, support.Records));
            return (result, membership?.RoomStateForTests ?? default, demand, atHash, admission.WorkspaceBytes);
        }
    }

    static (MapScopedSurfaces View, MapPreparedSupport Support, MapBoundFaceContext Bounds) Prepare(
        PlantCase plants, Action<MapScopedSurfaces>? beforePreparation = null)
    {
        var context = plants.Capture();
        var layer = context.Foliage!.Layers.Single(l => l.Id == plants.Layer);
        var scope = MapFoliageSupport.Scope(layer, new(0, 0), context.Resources.SurfaceSource.Surfaces, context.Resources.Transforms);
        var view = context.Acquire(scope);
        beforePreparation?.Invoke(view);
        var prepared = MapSupportPreparation.Prepare(view);
        var bounds = MapFoliageCandidateSupport.Context(view, prepared, new(default, default), new(new(8, 1), new(8, 1)),
            view.Scope.Limits.MaxInspectedFaces, out _);
        return (view, prepared, bounds);
    }

    static MapExactPoint Point(float x, float y, float z) =>
        new(MapExactValue.FromSingle(x), MapExactValue.FromSingle(y), MapExactValue.FromSingle(z));
}
