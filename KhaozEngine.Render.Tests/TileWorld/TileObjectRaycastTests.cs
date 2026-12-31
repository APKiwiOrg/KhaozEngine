using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Primitives;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Render3D;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>
/// Ray picking against object MODELS: the box tested is the box drawn, at the drawn transform, so a well's
/// roof counts as the well. The bounds are hand-built per test, because what is under test is the picking and
/// not the measuring (<see cref="TileObjectBoundsCacheTests"/> owns that half).
/// </summary>
public class TileObjectRaycastTests
{
    static TileWorldCatalogs Catalogs => TileRenderTestData.Catalogs;

    static TileWorldDocument World() => TileRenderTestData.GreyboxWorld();

    // A tall well-shaped box for every archetype asked about: 1.2 metres wide, 3 metres high, centred on the
    // anchor. Tall on purpose, so an oblique ray can cross the model high above the ground tile it stands on.
    static bool TallBox(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(-0.6f, 0f, -0.6f);
        max = new Vector3(0.6f, 3f, 0.6f);
        return true;
    }

    [Fact]
    public void An_oblique_ray_through_the_models_upper_half_names_the_object()
    {
        TileWorldDocument doc = World();
        TileObject well = doc.AddObject("wall", 40, 40, 0, 0);
        TileObjectArchetype archetype = Catalogs.Archetype("wall")!;
        Vector3 at = TileObjectProps.AnchorPosition(doc, archetype, well);

        // Enters the box at about 2.5 metres up, from far away and to the side: the ground tile this ray
        // eventually strikes is well behind the object, which is exactly the roof click the footprint join
        // could never answer.
        Vector3 target = at + new Vector3(0f, 2.5f, 0f);
        var origin = new Vector3(at.X + 30f, 12f, at.Z + 30f);
        var hits = new List<TileObjectHit>();

        Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, target - origin, 600f, TallBox, hits));
        Assert.Equal(well.Id, hits[0].ObjectId);
        Assert.Equal("wall", hits[0].ArchetypeId);
        Assert.True(hits[0].Distance > 0f);

        // And a ray past the model's top misses: the box is the whole answer, not the footprint under it.
        Vector3 above = at + new Vector3(0f, 4.5f, 0f);
        Assert.Equal(0, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, above - origin, 600f, TallBox, hits));
    }

    [Fact]
    public void Hits_order_nearest_first_and_an_exact_tie_takes_the_lower_id()
    {
        TileWorldDocument doc = World();
        TileObject near = doc.AddObject("wall", 40, 40, 0, 0);
        TileObject far = doc.AddObject("wall", 40, 44, 0, 0);
        TileObjectArchetype archetype = Catalogs.Archetype("wall")!;
        Vector3 nearAt = TileObjectProps.AnchorPosition(doc, archetype, near);
        Vector3 farAt = TileObjectProps.AnchorPosition(doc, archetype, far);

        // Down the line the two stand on, crossing both boxes at half height.
        var origin = new Vector3(nearAt.X, 1.5f, nearAt.Z + 20f);
        Vector3 direction = new Vector3(farAt.X, 1.5f, farAt.Z - 20f) - origin;
        var hits = new List<TileObjectHit>();

        Assert.Equal(2, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, direction, 600f, TallBox, hits));
        Assert.Equal(near.Id, hits[0].ObjectId);
        Assert.Equal(far.Id, hits[1].ObjectId);
        Assert.True(hits[0].Distance < hits[1].Distance);

        // Two objects on ONE tile are one box twice: identical entry distances, and the list still answers
        // the same way on every run because the tie goes to the lower id.
        TileWorldDocument stacked = World();
        TileObject second = stacked.AddObject("wall", 40, 40, 0, 0);
        TileObject first = stacked.AddObject("wall", 40, 40, 0, 0);
        Assert.True(second.Id < first.Id);
        Assert.Equal(2, TileObjectRaycast.Pick(stacked, Catalogs, 0, origin, direction, 600f, TallBox, hits));
        Assert.Equal(second.Id, hits[0].ObjectId);
    }

    [Fact]
    public void The_box_turns_with_the_drawn_rotation()
    {
        TileWorldDocument doc = World();
        TileObject turned = doc.AddObject("wall", 40, 40, 0, 1);
        TileObjectArchetype archetype = Catalogs.Archetype("wall")!;
        Vector3 at = TileObjectProps.AnchorPosition(doc, archetype, turned);
        float yaw = TileObjectProps.YawRadians(archetype, turned.Rotation);

        // A front-only snout box, nothing behind the anchor, so a flipped rotation sign cannot hide behind
        // symmetry (the actor clickbox review's lesson). The world-space probe points are the DRAW transform
        // applied to a local point inside and a local point mirrored outside, so this pins picker == draw
        // whatever the yaw convention's sign is.
        static bool Snout(TileObjectArchetype a, out Vector3 min, out Vector3 max)
        {
            min = new Vector3(-0.2f, 0f, 0.3f);
            max = new Vector3(0.2f, 1f, 0.9f);
            return true;
        }
        Vector3 inside = at + Vector3.Transform(new Vector3(0f, 0.5f, 0.6f), Matrix4x4.CreateRotationY(yaw));
        Vector3 outside = at + Vector3.Transform(new Vector3(0f, 0.5f, -0.6f), Matrix4x4.CreateRotationY(yaw));
        var hits = new List<TileObjectHit>();

        Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 0,
            inside with { Y = 20f }, -Vector3.UnitY * 40f, 600f, Snout, hits));
        Assert.Equal(turned.Id, hits[0].ObjectId);
        Assert.Equal(0, TileObjectRaycast.Pick(doc, Catalogs, 0,
            outside with { Y = 20f }, -Vector3.UnitY * 40f, 600f, Snout, hits));
    }

    [Fact]
    public void The_cut_and_the_skips_hold()
    {
        TileWorldDocument doc = World();
        TileObject well = doc.AddObject("wall", 40, 40, 0, 0);
        TileObjectArchetype archetype = Catalogs.Archetype("wall")!;
        Vector3 at = TileObjectProps.AnchorPosition(doc, archetype, well);
        var origin = new Vector3(at.X, 1.5f, at.Z + 20f);
        Vector3 direction = new Vector3(0f, 0f, -1f);
        var hits = new List<TileObjectHit>();

        // In unit-direction units the box is about 19.4 away: a cut short of it drops the hit.
        Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, direction, 600f, TallBox, hits));
        Assert.Equal(0, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, direction, 10f, TallBox, hits));

        // A bounds source with no box for the archetype drops the object rather than inventing one.
        static bool None(TileObjectArchetype a, out Vector3 min, out Vector3 max)
        {
            min = default;
            max = default;
            return false;
        }
        Assert.Equal(0, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, direction, 600f, None, hits));
    }

    [Fact]
    public void A_plane_pick_crosses_negative_empty_and_missing_regions_in_nearest_order()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(new RegionCoord(-1, -1));
        doc.GetOrCreateRegion(new RegionCoord(0, -1)); // Empty, with region (1, -1) missing beyond it.
        doc.GetOrCreateRegion(new RegionCoord(2, -1));
        TileObject far = doc.AddObject("wall", 128, -1, 0, 0);
        TileObject near = doc.AddObject("wall", -1, -1, 0, 0);
        TileObject upstairs = doc.AddObject("wall", -1, -1, 1, 0);
        static bool AcrossPlanes(TileObjectArchetype a, out Vector3 min, out Vector3 max)
        {
            min = new Vector3(-0.5f, -4f, -0.5f);
            max = new Vector3(0.5f, 4f, 0.5f);
            return true;
        }
        var origin = new Vector3(-10f, 1.5f, 0.5f);
        var hits = new List<TileObjectHit>();

        Assert.Equal(2, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, Vector3.UnitX, 160f, AcrossPlanes, hits));
        Assert.Equal(near.Id, hits[0].ObjectId);
        Assert.Equal(9f, hits[0].Distance);
        Assert.Equal(far.Id, hits[1].ObjectId);
        Assert.Equal(138f, hits[1].Distance);
        Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 1, origin, Vector3.UnitX, 160f, AcrossPlanes, hits));
        Assert.Equal(upstairs.Id, hits[0].ObjectId);
        Assert.Equal(0, TileObjectRaycast.Pick(doc, Catalogs, 2, origin, Vector3.UnitX, 160f, AcrossPlanes, hits));
        Assert.Equal(3, doc.Regions.Count);

        doc.RemoveRegion(new RegionCoord(-1, -1));
        Vector3 edge = origin with { Z = 0f };
        Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 0, edge, Vector3.UnitX, 160f, AcrossPlanes, hits));
        Assert.Equal(new TileObjectHit(far.Id, "wall", 138f), hits[0]);
    }

    [Fact]
    public void AnExistingBoundsSourceCanChangeItsAnswerBetweenPicks()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        TileObject target = doc.AddObject("wall", 10, 10, 0, 0);
        var hits = new List<TileObjectHit>();
        var origin = new Vector3(10.5f, 5f, -10.5f);
        float height = 1f;
        bool Bounds(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
        {
            min = new Vector3(-0.5f, 0f, -0.5f);
            max = new Vector3(0.5f, height, 0.5f);
            return true;
        }

        Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, -Vector3.UnitY, 5f, Bounds, hits));
        Assert.Equal(new TileObjectHit(target.Id, "wall", 4f), hits[0]);

        height = 2f;
        Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, -Vector3.UnitY, 5f, Bounds, hits));
        Assert.Equal(new TileObjectHit(target.Id, "wall", 3f), hits[0]);
    }

    [Fact]
    public void A_crowd_asks_once_for_each_archetype_and_keeps_the_box_and_the_turn_of_each_object()
    {
        const int Kinds = 20;
        TileWorldCatalogs catalogs = TileWorldCatalogs.LoadJson($$"""
            { "archetypes": [ {{string.Join(',', Enumerable.Range(0, Kinds).Select(i => $$"""
                { "id": "kind_{{i}}", "name": "kind_{{i}}", "meshRef": "kind_{{i}}.glb" }
                """))}} ] }
            """, "crowd");
        for (int i = 0; i < Kinds; i++) catalogs.Archetype($"kind_{i}")!.YawOffsetDegrees = i * 10.125f;

        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        // One row stands on the ray and the other beside it, so that not every candidate is hit.
        for (int i = 0; i < 80; i++)
            doc.AddObject($"kind_{i * 7 % Kinds}", 4 + i % 40, i < 40 ? 10 : 14, 0, (i + 2) % 4);

        var asked = new List<string>();
        bool Bounds(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
        {
            asked.Add(archetype.Id);
            int kind = int.Parse(archetype.Id["kind_".Length..]);
            min = new Vector3(-0.2f - kind * 0.01f, 0f, -0.3f);
            max = new Vector3(0.7f + kind * 0.01f, 1f + kind, 0.4f);
            return kind != 7;
        }
        var origin = new Vector3(2f, 0.5f, -10.55f);
        var expected = new List<(long Id, float Distance)>();
        foreach (TileObject o in doc.AllObjects())
        {
            TileObjectArchetype archetype = catalogs.Archetype(o.ArchetypeId)!;
            if (Bounds(archetype, out Vector3 min, out Vector3 max) &&
                RayMath.IntersectObbY(origin, Vector3.UnitX, TileObjectProps.AnchorPosition(doc, archetype, o),
                    TileObjectProps.YawRadians(archetype, o.Rotation), min, max, out float distance))
                expected.Add((o.Id, distance));
        }
        expected.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        Assert.Equal(38, expected.Count);

        asked.Clear();
        var hits = new List<TileObjectHit>();
        TileObjectRaycast.Pick(doc, catalogs, 0, origin, Vector3.UnitX, 60f, Bounds, hits);
        Assert.Equal(Enumerable.Range(0, Kinds).Select(i => $"kind_{i * 7 % Kinds}"), asked);
        Assert.Equal(expected.Select(e => e.Id), hits.Select(h => h.ObjectId));
        Assert.All(hits.Zip(expected), pair => Assert.Equal(pair.Second.Distance, pair.First.Distance, 4));

        // A thread that never picked starts with less room than the crowd needs, and the first archetypes keep their cut.
        TileObjectHit whole = hits.Find(h => h.ArchetypeId == "kind_2" && h.Distance < 10f);
        Assert.InRange(whole.Distance, 8f, 8.75f);
        var cut = new TileObjectCut(CutField(4f), new HashSet<string> { "kind_2" });
        var first = new Thread(() => TileObjectRaycast.Pick(doc, catalogs, 0, origin, Vector3.UnitX, 60f, Bounds, hits, cut));
        first.Start();
        first.Join();
        Assert.Equal(9f, hits.Find(h => h.ObjectId == whole.ObjectId).Distance);
        Assert.Equal(expected.Count, hits.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_id_that_leads_elsewhere_spoils_no_pick(bool shared)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        TileObject first = doc.AddObject("wall", 10, 10, 0, 0), second = doc.AddObject("wall", 14, 10, 0, 0);
        if (shared)
        {
            var twin = new TileObject { Id = first.Id, ArchetypeId = "tree", X = 74, Z = 10 };
            doc.GetOrCreateRegion(new(1, 0)).Objects.Add(twin);
            doc.RebuildObjectIndex();
            Assert.Same(twin, doc.FindObject(first.Id));
        }
        else
        {
            first.Id = 77;
            Assert.Null(doc.FindObject(first.Id));
        }
        var asked = new List<string>();
        bool Bounds(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
        {
            asked.Add(archetype.Id);
            return TallBox(archetype, out min, out max);
        }
        var hits = new List<TileObjectHit>();

        TileObjectRaycast.Pick(doc, Catalogs, 0, new Vector3(5f, 1f, -10.5f), Vector3.UnitX, 20f, Bounds, hits);

        Assert.Equal(["wall"], asked);
        Assert.Equal([(first.Id, "wall"), (second.Id, "wall")], hits.Select(h => (h.ObjectId, h.ArchetypeId)));
        Assert.Equal(4f, hits[1].Distance - hits[0].Distance, 4);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the order of the cut set edits instead
    public void A_pick_answers_for_the_world_before_its_bounds_source_or_cut_set_edits_it(bool inCut)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        TileObject gone = doc.AddObject("wall", 10, 10, 0, 0), renamed = doc.AddObject("tree", 14, 10, 0, 0);
        void Edit()
        {
            doc.RemoveObject(gone.Id);
            renamed.ArchetypeId = "bush";
        }
        bool Box(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
        {
            if (!inCut) Edit();
            return TallBox(archetype, out min, out max);
        }
        var opted = new SortedSet<string>(["none"], Comparer<string>.Create((left, right) =>
        {
            if (inCut) Edit();
            return string.CompareOrdinal(left, right);
        }));
        var hits = new List<TileObjectHit>();
        void Pick(TileObjectCut cut) =>
            TileObjectRaycast.Pick(doc, Catalogs, 0, new Vector3(5f, 1f, -10.5f), Vector3.UnitX, 20f, Box, hits, cut);

        Pick(new TileObjectCut(CutField(4f), opted));
        Assert.Equal([(gone.Id, "wall"), (renamed.Id, "tree")], hits.Select(h => (h.ObjectId, h.ArchetypeId)));
        Pick(default);
        Assert.Equal([(renamed.Id, "bush")], hits.Select(h => (h.ObjectId, h.ArchetypeId)));
    }

    [Fact]
    public void A_bounds_source_may_pick_while_it_is_asked()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        TileObject wall = doc.AddObject("wall", 10, 10, 0, 0);
        TileObject tree = doc.AddObject("tree", 10, 10, 0, 0);
        TileObject bush = doc.AddObject("bush", 30, 10, 0, 0);
        var inner = new List<TileObjectHit>();
        bool Bounds(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
        {
            TileObjectRaycast.Pick(doc, Catalogs, 0, new Vector3(30.5f, 9f, -10.5f), -Vector3.UnitY, 10f, TallBox, inner);
            return CutBoxes(archetype, out min, out max);
        }
        var hits = new List<TileObjectHit>();

        // The second pick finds what the first one left on this thread.
        for (int pick = 0; pick < 2; pick++)
        {
            TileObjectRaycast.Pick(doc, Catalogs, 0, new Vector3(10.5f, 9f, -10.5f), -Vector3.UnitY, 10f, Bounds, hits);
            Assert.Equal([new(tree.Id, "tree", 6f), new(wall.Id, "wall", 7.25f)], hits);
            Assert.Equal([new(bush.Id, "bush", 6f)], inner);
        }
    }

    [Fact]
    public void CutBoxReturnsFirstVisibleDistance()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        TileObject tree = doc.AddObject("tree", 10, 10, 0, 0);
        TileObject wall = doc.AddObject("wall", 10, 10, 0, 0);
        var hits = new List<TileObjectHit>();
        var origin = new Vector3(10.5f, 0.5f, -10.5f);
        Vector3 direction = Vector3.UnitY * 2f;
        var cut = new TileObjectCut(CutField(2f), new HashSet<string> { "tree" });

        Assert.Equal(2, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, direction, 4f, CutBoxes, hits, cut));
        Assert.Equal(wall.Id, hits[0].ObjectId);
        Assert.Equal(0.5f, hits[0].Distance);
        Assert.Equal(tree.Id, hits[1].ObjectId);
        Assert.Equal(0.75f, hits[1].Distance);
    }

    [Theory]
    [InlineData(2f, 0.75f)] // The first visible point equals maxDistance.
    [InlineData(3f, 4f)] // The only uncut point equals the box exit.
    [InlineData(4f, 4f)] // The whole box segment is cut.
    public void CutBoxSegmentIsHalfOpen(float top, float maxDistance)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        TileObject tree = doc.AddObject("tree", 10, 10, 0, 0);
        var hits = new List<TileObjectHit>();
        var origin = new Vector3(10.5f, 0.5f, -10.5f);
        var cut = new TileObjectCut(CutField(top), new HashSet<string> { "tree" });
        Assert.Equal(0, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, Vector3.UnitY * 2f,
            maxDistance, CutBoxes, hits, cut));
        Assert.DoesNotContain(hits, h => h.ObjectId == tree.Id);
    }

    [Fact]
    public void DefaultNullAndNonOptedInCutsRetainTheOriginalHit()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(default);
        TileObject tree = doc.AddObject("tree", 10, 10, 0, 0);
        var hits = new List<TileObjectHit>();
        var origin = new Vector3(10.5f, 0.5f, -10.5f);
        foreach (TileObjectCut cut in new TileObjectCut[]
        {
            default, new(null, new HashSet<string> { "tree" }), new(CutField(4f), new HashSet<string> { "wall" }),
        })
        {
            Assert.Equal(1, TileObjectRaycast.Pick(doc, Catalogs, 0, origin, Vector3.UnitY,
                4f, CutBoxes, hits, cut));
            Assert.Equal(tree.Id, hits[0].ObjectId);
            Assert.Equal(0f, hits[0].Distance);
        }
    }

    static bool CutBoxes(TileObjectArchetype archetype, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(-0.5f, archetype.Id == "wall" ? 1.5f : 0f, -0.5f);
        max = new Vector3(0.5f, archetype.Id == "wall" ? 1.75f : 3f, 0.5f);
        return true;
    }

    static InteriorHeightField CutField(float top) => InteriorHeightFieldBuilder.Build(
        [new InteriorVolume
        {
            Outline = [new(10f, -11f), new(11f, -11f), new(11f, -10f), new(10f, -10f)],
            FloorY = 0f, CeilingY = top,
        }], new InteriorWindow(new Vector2(10f, -11f), 0.25f, 4), new InteriorEncoding(0f, 0.01f));

    [Fact]
    public void Only_anchors_inside_the_padded_rect_are_candidates_even_for_a_wide_box()
    {
        var doc = new TileWorldDocument();
        foreach (RegionCoord region in new[] { new RegionCoord(-1, -1), new RegionCoord(0, 0) })
            doc.GetOrCreateRegion(region);
        TileObject low = doc.AddObject("wall", -8, -8, 0, 0);
        TileObject high = doc.AddObject("wall", 8, 8, 0, 0);
        doc.AddObject("wall", -9, -8, 0, 0);
        doc.AddObject("wall", 9, 8, 0, 0);
        doc.AddObject("wall", -8, -9, 0, 0);
        doc.AddObject("wall", 8, 9, 0, 0);
        static bool WideBox(TileObjectArchetype a, out Vector3 min, out Vector3 max)
        {
            min = new Vector3(-100f, 0f, -100f);
            max = new Vector3(100f, 1f, 100f);
            return true;
        }
        var hits = new List<TileObjectHit>();

        // A vertical ray at tile (0, 0) searches [-8, 9) on both axes, including the padded corners.
        Assert.Equal(2, TileObjectRaycast.Pick(doc, Catalogs, 0, new Vector3(0f, 10f, 0f),
            -Vector3.UnitY, 20f, WideBox, hits));
        Assert.Equal(low.Id, hits[0].ObjectId);
        Assert.Equal(high.Id, hits[1].ObjectId);
        Assert.Equal(0, TileObjectRaycast.Pick(doc, Catalogs, 0, new Vector3(0f, 10f, 0f),
            -Vector3.UnitY, 9f, WideBox, hits)); // Entry at the maximum distance stays excluded.
    }
}
