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
    [InlineData("nested-and-adjoining-rooms")]
    [InlineData("room-wall-line")]
    [InlineData("room-over-a-chunk-border")]
    [InlineData("room-past-its-parent-beside")]
    [InlineData("portal-line-of-a-room")]
    [InlineData("turned-room")]
    public void PreparedRooms_MatchEveryDecisionAndSample(string name) =>
        MapFoliagePreparedAnswers.Compare(MapFoliageReferenceCases.All[name](),
            new() { MembershipWork = new() { EveryPrismForTests = true } });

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
        long before = MapPrismGeometry.ThreadCompiledPolygons;
        Assert.Equal(MapMembershipStatus.Resolved, Query(portal).Status);
        Assert.Equal(0, MapPrismGeometry.ThreadCompiledPolygons - before);
        var failure = Query(beyond);
        Assert.Equal(MapMembershipStatus.MissingGeometry, failure.Status);
        Assert.Equal(1, MapPrismGeometry.ThreadCompiledPolygons - before);
        Assert.Equal(failure.Status, Query(beyond).Status);
        Assert.Equal(MapMembershipStatus.Resolved, Query(portal).Status);
        Assert.Equal(1, MapPrismGeometry.ThreadCompiledPolygons - before);
        Assert.Equal(exact.QueryExact(beyond).Status, failure.Status);
        Assert.Equal(exact.QueryExact(portal).Fragment, Query(portal).Fragment);

        MapMembershipResult Query(MapExactPoint point) => prepared.Membership.QueryExact(point, bounds, [], out _);
    }

    [Fact]
    public void PreparedRooms_KeepTheSceneDigestAdmission()
    {
        var (view, prepared, bounds) = Prepare(MapFoliageReferenceCases.All["nested-and-adjoining-rooms"]());
        var point = Point(2.5f, 2, 2.5f);
        var exact = new MapSpaceMembership(view);
        var resolved = prepared.Membership.QueryExact(point, bounds, [], out _);
        Assert.Equal(MapMembershipStatus.Resolved, resolved.Status);

        using var scope = new MapSceneAdmission(new(MaxPreparedBytes: 0)).Enter();
        Assert.NotNull(resolved.Fragment);
        var expected = Assert.Throws<MapSceneCapacityException>(() => exact.QueryExact(point, bounds, [], out _));
        var actual = Assert.Throws<MapSceneCapacityException>(() => prepared.Membership.QueryExact(point, bounds, [], out _));
        Assert.Equal(nameof(MapSceneLimits.MaxPreparedBytes), actual.LimitName);
        Assert.Equal((expected.Requested, expected.Allowance), (actual.Requested, actual.Allowance));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2291")]
    public void RoomCompiles_ScaleWithTheRoomsInView(bool sceneAdmission)
    {
        var (view, prepared, bounds) = Prepare(MapFoliageReferenceCases.All["nested-and-adjoining-rooms"]());
        var rooms = MapSpaceGeometry.Records(view).OfType<MapPrismDomain>().ToArray();
        Assert.NotEmpty(rooms);
        var admission = sceneAdmission ? new MapSceneAdmission(new()) : null;
        using var scope = admission?.Enter();
        using var preparation = admission?.BeginPreparation();
        long before = MapPrismGeometry.ThreadCompiledPolygons;
        Assert.Equal(MapMembershipStatus.Resolved, Query(2.5f, 2.5f).Status);
        Assert.Equal(rooms.Length, MapPrismGeometry.ThreadCompiledPolygons - before);
        for (int cell = 1; cell < 7; cell++)
            Assert.Equal(MapMembershipStatus.Resolved, Query(cell + 0.25f, 2.25f).Status);
        Assert.Equal(rooms.Length, MapPrismGeometry.ThreadCompiledPolygons - before);

        MapMembershipResult Query(float x, float z) => prepared.Membership.QueryExact(Point(x, 2, z), bounds, [], out _);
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
