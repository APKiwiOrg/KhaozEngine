using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesSlope;

namespace KhaozEngine.Tests.Movement;

/// <summary>Drops down a slope on a path world, which a body proves from the record in the file.</summary>
[Collection("AllocSensitive")]
public sealed class GroundPiecesSlopeTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(6, false)]
    [InlineData(9, false)]
    [InlineData(6, true)]
    public void TheRecordOfADropSaysWhatTheBakeFound(int cut, bool acrossSquares)
    {
        using var scene = new PiecesSlope(cut, acrossSquares);
        Assert.Equal(cut is not 0, scene.Source != scene.Landing);

        (ContactTerrainDropCertificate baked, ContactTerrainDropCertificate read) = Certificates(scene);

        Assert.Equal(RecordedDescent.Of(baked), RecordedDescent.Of(read));
        Assert.Equal((baked.From, baked.To), (read.From, read.To));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(3, false, false)]
    [InlineData(6, false, false)]
    [InlineData(6, false, true)]
    [InlineData(9, false, false)]
    [InlineData(6, true, false)]
    [InlineData(6, true, true)]
    public void ADropDownASlopeOverPiecesIsThatOfTheWholeMapTickForTick(int cut, bool acrossSquares, bool run)
    {
        using var scene = new PiecesSlope(cut, acrossSquares);

        List<WalkTick> whole = scene.Walk(scene.Whole, run).Go(240), pieces = scene.Walk(scene.Pieces.Navigation, run).Go(240);

        Assert.Contains(whole, tick => tick.Status == RangeMoveStatus.Dropping);
        Assert.Equal(RangeMoveStatus.InRange, whole[^1].Status);
        PiecesWalk.Same(whole, pieces);
    }

    [Fact]
    public void ADropSoShortThatItsEndsShareColumnsIsThatOfTheWholeMap()
    {
        using var scene = new ContactTerrainFixture(1.5f, terrainEvidence: true, minX: -0.9375f, width: 0.1f);
        GroundNavigation whole = Bake(scene);
        using PathWorldLoader pieces = new PathWorldLoader(whole).LoadAll();
        NavLink link = whole.Graph.Links.First(link => link.Kind == NavLinkKind.Drop);
        Assert.Equal((ContactDropRoute.Terrain, 3), (whole.Terrain!.Route(link), link.ToX - link.FromX));
        Vector3 from = ContactDropProof.Feet(whole.Graph.Space.Layers[link.FromLayer], link.FromX, link.FromZ);
        Vector3 to = ContactDropProof.Feet(whole.Graph.Space.Layers[link.ToLayer], link.ToX, link.ToZ);

        List<WalkTick> expected = Walk(whole, scene.Context, from, to).Go(240);

        Assert.Equal(RangeMoveStatus.InRange, expected[^1].Status);
        PiecesWalk.Same(expected, Walk(pieces.Navigation, scene.Context, from, to).Go(240));
        // Off the middle of one end a body touches columns that only come near the other.
        (ContactTerrainDropCertificate baked, ContactTerrainDropCertificate read) = Certificates(whole, pieces.Navigation, link, from, to);
        float[] off = [-0.12f, 0f, 0.12f];
        foreach (Vector3 end in new[] { from, to })
            foreach (float x in off)
                foreach (float z in off)
                    Assert.Equal(baked.Ground.Accepts(end + new Vector3(x, 0f, z)), read.Ground.Accepts(end + new Vector3(x, 0f, z)));
        Assert.True(baked.Ground.Accepts(to + 0.12f * Vector3.UnitZ));
    }

    [Fact]
    public void ASlopeOverASolidIsProvedWithItsSidesToo()
    {
        using var scene = new PiecesSlope(cut: 6, extra: Buried);
        (ContactTerrainDropCertificate baked, ContactTerrainDropCertificate read) = Certificates(scene);
        Assert.Contains(baked.FaceSets(), row => !row.Face.Analytic);
        Assert.Equal(RecordedDescent.Of(baked), RecordedDescent.Of(read));

        List<WalkTick> whole = scene.Walk(scene.Whole).Go(240);

        Assert.Equal(RangeMoveStatus.InRange, whole[^1].Status);
        PiecesWalk.Same(whole, scene.Walk(scene.Pieces.Navigation).Go(240));
        using var without = new ContactTerrainFixture(4, terrainEvidence: true);
        Assert.Equal(RangeMoveStatus.Blocked, scene.Walk(scene.Whole, context: without.Context).Tick().Status);
        Assert.Equal(RangeMoveStatus.Blocked, scene.Walk(scene.Pieces.Navigation, context: without.Context).Tick().Status);

        static void Buried(IPhysicsWorld world, OrdinaryMovementRegistration.Builder builder)
            => ContactNavigationFixture.Box(world, builder, "buried", new(0.9f, -1.5f, -2f), new(1.6f, -1f, 2f));
    }

    // The box stands in the live world alone. Movers step past what reaches no higher than a step beside them.
    [Theory]
    [InlineData(-0.1f, 4.1f, 0.125f, false)]
    [InlineData(0.15f, 4.8f, 0.325f, false)]
    [InlineData(0.5f, 2.6f, 0.125f, false)]
    [InlineData(0.5f, 3.4f, -0.1f, false)]
    [InlineData(0.95f, 0.9f, 0.3f, false)]
    [InlineData(1.3f, 0.05f, 0.125f, false)]
    [InlineData(1.45f, 1.2f, 0.35f, false)]
    [InlineData(0.5f, 2.6f, 0.7f, true)]
    public void AShapeThatNoRecordKnowsStopsABodyWhenItStandsOnItsWay(float x, float y, float z, bool beside)
    {
        using var scene = new PiecesSlope(cut: 6);
        var middle = new Vector3(x, y, z);
        using var live = new ContactTerrainFixture(4, terrainEvidence: true, extra: (world, builder) =>
            ContactNavigationFixture.Box(world, builder, "stranger", middle - new Vector3(0.05f), middle + new Vector3(0.05f)));

        foreach (GroundNavigation map in new[] { scene.Whole, scene.Pieces.Navigation })
        {
            PiecesWalk walk = scene.Walk(map, context: live.Context);
            List<WalkTick> ticks = walk.Go(240);

            Assert.Equal(beside, ticks.Exists(tick => tick.Status == RangeMoveStatus.Dropping));
            Assert.Equal(beside ? RangeMoveStatus.InRange : RangeMoveStatus.Blocked, ticks[^1].Status);
            if (!beside) Assert.Equal(Above, walk.Feet);
        }
    }

    [Fact]
    public void ANameThatNoOwnerCanHaveIsRefusedByTheWriterAndNoOtherIs()
    {
        using var scene = new PiecesSlope(cut: 0);
        PhysicsNavColumns ground = scene.Whole.Footprint.Columns;
        var body = new khaoz_nav_square_body { numbers = GroundNativeMapBuilder.Body(scene.Whole) };
        int[] spaces = [.. Enumerable.Range(0, 0x10000).Where(letter => char.IsWhiteSpace((char)letter))];
        foreach (int letter in spaces.SelectMany(space => new[] { space - 1, space, space + 1 }).Distinct())
        {
            string name = ((char)letter).ToString();
            bool owns = !char.IsWhiteSpace((char)letter);
            Assert.Equal(owns, Record.Exception(() => new MovementSupportKey(name, name)) is null);

            Assert.True(owns == Takes(name, "terrain") && owns == Takes("world", name), $"U+{letter:X4}");
        }

        bool Takes(string world, string local)
        {
            GroundNativeDescents records = GroundNativeDescents.Of(scene.Whole);
            byte[] first = Encoding.UTF8.GetBytes(world), second = Encoding.UTF8.GetBytes(local);
            Assert.Single(records.Owners);
            records.Owners[0] = new() { world_bytes = (uint)first.Length, local_bytes = (uint)second.Length };
            records.Names.Clear();
            records.Names.AddRange([.. first, .. second]);
            return PathWorldFixture.TryWrite(scene.Whole, ground, body, 0, 0, PathWorldPlace.AtTheOrigin(ground.Options),
                ground.Water, records) is not null;
        }
    }

    [Fact]
    public void SolidsKeepTheirOrderWhicheverDropPassesOneFirst()
    {
        // The first drops of the map pass only the second solid.
        using var scene = new PiecesSlope(cut: 0, extra: (world, builder) =>
        {
            ContactNavigationFixture.Box(world, builder, "a", new(0.2f, -1.5f, 0.55f), new(0.8f, -1f, 2f));
            ContactNavigationFixture.Box(world, builder, "b", new(0.2f, -1.5f, -2f), new(0.8f, -1f, 0f));
        });

        GroundNativeDescents records = GroundNativeDescents.Of(scene.Whole);

        List<string[]> passed = [.. records.Drops.Select(drop => records.Faces
            .GetRange((int)drop.first_face, (int)drop.face_count).Where(face => face.ground == 0)
            .OrderBy(face => face.address).Select(face => Owner(records, face.owner)).Distinct().ToArray())];
        Assert.Equal(["b"], passed[0]);
        Assert.Contains(passed, owners => owners.Length == 2);
        Assert.All(passed, owners => Assert.Equal(owners.Order(StringComparer.Ordinal), owners));

        static string Owner(GroundNativeDescents records, uint owner)
        {
            khaoz_nav_shape_owner name = records.Owners[(int)owner];
            int first = records.Owners[..(int)owner].Sum(before => (int)(before.world_bytes + before.local_bytes));
            return Encoding.UTF8.GetString([.. records.Names.GetRange(first + (int)name.world_bytes, (int)name.local_bytes)]);
        }
    }

    [Fact]
    public void ABodyDropsOverAnEdgeAndThenDownASlopeAsOnTheWholeMap()
    {
        var top = new Vector3(-1.875f, 6f, 0.125f);
        using var scene = new PiecesSlope(cut: 12, minX: -2.5f, extra: (world, builder) =>
            ContactNavigationFixture.Box(world, builder, "step", new(-8f, 4f, -8f), new(-1.5f, top.Y, 8f)));

        PiecesWalk walk = scene.Walk(scene.Whole, from: top);
        List<WalkTick> whole = walk.Go(360);

        Assert.Equal(RangeMoveStatus.InRange, whole[^1].Status);
        float between = Above.Y + Tuning.CapsuleHalfHeight;
        int stands = whole.FindIndex(tick => MathF.Abs(tick.Position.Y - between) < 0.01f);
        Assert.Contains(whole[..stands], tick => tick.Status == RangeMoveStatus.Dropping);
        Assert.Contains(whole[stands..], tick => tick.Status == RangeMoveStatus.Dropping && tick.Position.Y < between - 1f);
        PiecesWalk.Same(whole, scene.Walk(scene.Pieces.Navigation, from: top).Go(360));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangeLeavesABodyAloneFromItsFirstStepDownTheSlopeToItsLast(bool unloads)
    {
        using var scene = new PiecesSlope(cut: 6);
        List<WalkTick> undisturbed = scene.Walk(scene.Whole).Go(240);
        int first = undisturbed.FindIndex(tick => tick.Status == RangeMoveStatus.Dropping);
        int last = undisturbed.FindLastIndex(tick => tick.Status == RangeMoveStatus.Dropping);
        Assert.InRange(last - first, 10, 200);
        for (int at = 0; at < undisturbed.Count; at++)
        {
            PiecesWalk walk = scene.Walk(scene.Pieces.Navigation);
            var ticks = new List<WalkTick>();
            for (int tick = 0; tick < at; tick++) ticks.Add(walk.Tick());

            if (unloads)
            {
                if (at == 0) scene.Pieces.Unload(scene.Landing);
                else scene.Pieces.Unload(scene.Source, scene.Landing);
            }
            else Assert.Equal(0u, scene.Pieces.Edit(scene.Landing).reason);

            bool holds = at > first && at <= last + 1;
            Assert.Equal(holds ? 1UL : 0UL, scene.Pieces.OldBlocks.drops);
            if (holds)
            {
                while (ticks.Count <= last) ticks.Add(walk.Tick());
                PiecesWalk.Same(undisturbed[..ticks.Count], ticks);
            }
            if (unloads)
            {
                if (at <= first)
                {
                    int waitTicks = at == 0 ? 210 : 20;
                    Assert.All(walk.Go(waitTicks), tick => Assert.Equal(RangeMoveStatus.WaitingForPath, tick.Status));
                }
                scene.Pieces.LoadAll();
            }
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);
            Assert.Equal(0f, walk.Feet.Y, 3);
            Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);
        }
    }

    [Fact]
    public void GroundThatIsCutInOtherTrianglesBlocksTheDropUntilTheMapHasThem()
    {
        using var scene = new PiecesSlope(cut: 6);
        using var edited = new ContactTerrainFixture(4, terrainEvidence: true, otherDiagonal: true);
        GroundNavigation after = Bake(edited);
        NavGrid was = scene.Whole.Graph.Space.Layers.Single(), now = after.Graph.Space.Layers.Single();
        for (int z = 0; z < was.Height; z++)
            for (int x = 0; x < was.Width; x++) Assert.Equal(was.SurfaceHeightAt(x, z), now.SurfaceHeightAt(x, z));

        GroundNavigation map = scene.Pieces.Navigation;
        Refuses(scene.Whole);
        Refuses(map);
        NavPath route = map.Planner.FindPath(Above, Below, map.AgentRadius, PathQueryBudget.Default);
        Assert.Equal(NavRouteAnswer.Yes, map.Map.Routes.Drop(route, route.Waypoints.Count - 1, out NavRouteDrop drop));
        Assert.Equal(RangeMoveStatus.Blocked, new ContactDropFollower(map, drop.Traversal, drop.World)
            .Tick(Standing(Above), Tuning, false, PiecesWalk.Dt, edited.Context, null, out _, out _).Status);
        Assert.False(drop.World!.IsHeld);
        scene.Pieces.Unload(scene.Source, scene.Landing);
        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);

        scene.Pieces.Show(after);
        scene.Pieces.LoadAll();
        PiecesWalk again = scene.Walk(scene.Pieces.Navigation, context: edited.Context);
        Assert.Equal(RangeMoveStatus.InRange, again.Go(240)[^1].Status);

        void Refuses(GroundNavigation map)
        {
            PiecesWalk walk = scene.Walk(map, context: edited.Context);
            var blocked = (RangeMoveStatus.Blocked, ContactDropRuntimeRefusal.ShapesChanged);
            RangeSteering first = walk.Steer();
            Assert.Equal(blocked, (first.Status, first.DropRefusal));
            NavPath? route = walk.Mover.ActivePathForTests;

            Assert.All(walk.Go(180), tick => Assert.Equal(RangeMoveStatus.Blocked, tick.Status));
            RangeSteering afterSixSeconds = walk.Steer();
            Assert.Equal(blocked, (afterSixSeconds.Status, afterSixSeconds.DropRefusal));
            Assert.Same(route, walk.Mover.ActivePathForTests);
            Assert.Equal(Above, walk.Feet);
        }
    }

    private static (ContactTerrainDropCertificate Baked, ContactTerrainDropCertificate Read) Certificates(PiecesSlope scene)
        => Certificates(scene.Whole, scene.Pieces.Navigation, scene.Link, Above, Below);

    private static (ContactTerrainDropCertificate Baked, ContactTerrainDropCertificate Read) Certificates(GroundNavigation whole,
        GroundNavigation pieces, NavLink link, Vector3 from, Vector3 to)
    {
        Assert.True(whole.Terrain!.TryGet(link, out ContactTerrainDropCertificate? baked));
        NavPath route = pieces.Planner.FindPath(from, to, pieces.AgentRadius, PathQueryBudget.Default);
        return (baked!, RecordedDescent.Read(pieces, route));
    }
}
