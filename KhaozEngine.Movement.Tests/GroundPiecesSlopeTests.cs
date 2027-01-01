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

            if (unloads) scene.Pieces.Unload(scene.Source, scene.Landing);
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
                if (at <= first) Assert.Equal(RangeMoveStatus.WaitingForPath, walk.Go(20)[^1].Status);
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

        PiecesWalk walk = scene.Walk(scene.Whole, context: edited.Context);
        Refuses(walk);
        walk = scene.Walk(scene.Pieces.Navigation, context: edited.Context);
        Refuses(walk);
        scene.Pieces.Unload(scene.Source, scene.Landing);
        Assert.Equal(0UL, scene.Pieces.OldBlocks.drops);

        scene.Pieces.Show(after);
        scene.Pieces.LoadAll();
        walk = scene.Walk(scene.Pieces.Navigation, context: edited.Context);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(240)[^1].Status);

        void Refuses(PiecesWalk walk)
        {
            for (int tick = 0; tick < 2; tick++)
            {
                RangeSteering refused = walk.Mover.Tick(walk.Body, Tuning, walk.Target, 0.01f, false, PiecesWalk.Dt,
                    edited.Context);
                Assert.Equal((RangeMoveStatus.Blocked, ContactDropRuntimeRefusal.ShapesChanged),
                    (refused.Status, refused.DropRefusal));
            }
            Assert.Equal(Above, walk.Feet);
        }
    }

    private static (ContactTerrainDropCertificate Baked, ContactTerrainDropCertificate Read) Certificates(PiecesSlope scene)
    {
        Assert.True(scene.Whole.Terrain!.TryGet(scene.Link, out ContactTerrainDropCertificate? baked));
        GroundNavigation map = scene.Pieces.Navigation;
        NavPath route = map.Planner.FindPath(Above, Below, map.AgentRadius, PathQueryBudget.Default);
        return (baked!, RecordedDescent.Read(map, route));
    }
}
