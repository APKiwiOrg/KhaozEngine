using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Editing;

/// <summary>Collision through its public names while a world is edited, taken back or read by several threads.</summary>
public sealed class TileEditCollisionTests
{
    static readonly TileRect Tile = new(4, 4, 1, 1);
    static readonly RegionCoord Home = default, East = new(1, 0);

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void A_region_with_another_plane_count_refuses_every_bake_and_leaves_the_map(int planes)
    {
        var doc = TileWorldTestData.FlatWorld(2, Home, East);
        var catalogs = TileWorldCatalogs.Greybox();
        var map = TileCollisionBaker.Bake(doc, catalogs);
        doc.SetSettings(4, 4, 0, TileSettings.Blocked);
        doc.PlaneCount = planes;

        foreach (Action refused in (Action[])
            [() => TileCollisionBaker.Bake(doc, catalogs), () => TileCollisionBaker.Bake(doc, catalogs, (_, _, _) => false)])
        {
            var error = Assert.Throws<TileWorldException>(refused);
            Assert.Equal((TileWorldRefusal.RegionPlaneCountMismatch, 2, planes), (error.Reason, error.ActualPlaneCount, error.ExpectedPlaneCount));
            Assert.Equal(Home, error.Region);
        }
        var mismatch = Assert.Throws<TileWorldException>(() => TileCollisionBaker.Rebake(map, doc, catalogs, Tile, 0));
        Assert.Equal((TileWorldRefusal.CollisionPlaneCountMismatch, 2, planes), (mismatch.Reason, mismatch.ActualPlaneCount, mismatch.ExpectedPlaneCount));
        var fitting = new TileCollisionMap(planes);
        var region = Assert.Throws<TileWorldException>(() => TileCollisionBaker.Rebake(fitting, doc, catalogs, Tile, 0));
        Assert.Equal((TileWorldRefusal.RegionPlaneCountMismatch, Home), (region.Reason, region.Region));
        Assert.Empty(fitting.Regions);
        Assert.Equal(TileCollisionFlags.None, map.Get(4, 4, 0));

        doc.PlaneCount = 2;
        TileCollisionBaker.Rebake(map, doc, catalogs, Tile, 0);
        Assert.Equal(TileCollisionFlags.Blocked, map.Get(4, 4, 0));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, true)]
    public void A_bake_of_loaded_regions_refuses_a_plane_count_that_no_map_has(int planes, bool groundRule)
    {
        var doc = TileWorldTestData.FlatWorld(1);
        doc.PlaneCount = planes;
        var catalogs = TileWorldCatalogs.Greybox();

        Assert.Throws<ArgumentOutOfRangeException>("planeCount", () => groundRule
            ? TileCollisionBaker.Bake(doc, catalogs, (_, _, _) => false)
            : TileCollisionBaker.Bake(doc, catalogs));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_bake_inside_a_step_sees_its_edits_and_the_next_one_how_the_step_ended(bool fails)
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var editor = new TileEditingDocument(doc, catalogs);
        var own = TileCollisionBaker.Bake(doc, catalogs);
        var failure = new InvalidOperationException("The command failed.");
        var command = new GameCommand(d =>
        {
            // The inner step is kept, also when the command around it fails.
            Block(4).Apply(d);
            Assert.Equal(TileCollisionFlags.Blocked, TileCollisionBaker.Bake(d, catalogs).Get(4, 4, 0));
            TileCollisionBaker.Rebake(own, d, catalogs, Tile, 0);
            Assert.Equal(TileCollisionFlags.Blocked, own.Get(4, 4, 0));
            Assert.Equal(TileCollisionFlags.None, editor.Collision.Get(4, 4, 0));
            if (fails) throw failure;
        });

        if (fails) Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => editor.Execute(command)));
        else editor.Execute(command);

        var expected = fails ? TileCollisionFlags.None : TileCollisionFlags.Blocked;
        TileCollisionBaker.Rebake(own, doc, catalogs, Tile, 0);
        Assert.Equal(expected, own.Get(4, 4, 0));
        Assert.Equal(expected, editor.Collision.Get(4, 4, 0));
        Assert.Equal(expected, TileCollisionBaker.Bake(doc, catalogs).Get(4, 4, 0));
    }

    [Fact]
    public void Collision_that_was_accepted_goes_back_when_its_step_does_not_complete()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var editor = new TileEditingDocument(doc, catalogs);
        editor.Execute(Block(4));
        TileDirtyRect[] pending = [.. editor.PendingRebuilds];
        doc.SetSettings(5, 4, 0, TileSettings.Blocked);
        doc.GetOrCreateRegion(East);

        using (var follower = editor.Follow())
        {
            follower.Prepare([new(new(5, 4, 1, 1), 0), new(East.Rect, 0)], new(Block(5), null, []));
            follower.Accept();
            Assert.Equal(TileCollisionFlags.Blocked, editor.Collision.Get(5, 4, 0));
            Assert.Equal([Home, East], editor.Collision.Regions);
        }

        Assert.Equal(TileCollisionFlags.None, editor.Collision.Get(5, 4, 0));
        Assert.Equal(TileCollisionFlags.Blocked, editor.Collision.Get(4, 4, 0));
        Assert.Equal([Home], editor.Collision.Regions);
        Assert.Equal(pending, editor.PendingRebuilds);
        editor.Collision.EnsureRegion(East);
    }

    public enum ShowFault { UnknownOutcome, LostDocument }

    /// <summary>The failure itself stays quiet. What it must not leave is a world that the next question reads wrong.</summary>
    [Theory]
    [InlineData(ShowFault.UnknownOutcome)]
    [InlineData(ShowFault.LostDocument)]
    public void A_step_whose_version_cannot_be_shown_stands_and_the_next_question_starts_clean(ShowFault fault)
    {
        var doc = TileWorldTestData.FlatWorld(1, Home, East);
        var catalogs = TileWorldCatalogs.Greybox();
        var editor = new TileEditingDocument(doc, catalogs);
        var native = TileNativeWorld.Of(doc);
        ulong lineage = native.Shown!.Lineage;
        editor.Execute(new GameCommand(_ => { }, merge: () =>
        {
            // The rebake of the next step is prepared by now, and only the showing is left.
            if (fault == ShowFault.UnknownOutcome) native.FailAfterPublishForTests();
            else Assert.Equal(0, KhaozNative.khaoz_worldstore_destroy_document(native.WriterForTests));
        }));

        editor.Execute(Block(4));

        Assert.Equal(TileCollisionFlags.Blocked, editor.Collision.Get(4, 4, 0));
        Assert.Equal(2, editor.History.UndoDepth);
        editor.Execute(Block(8));
        Assert.Equal((doc.Now, fault == ShowFault.LostDocument), (native.Shown!.At, native.Shown.Lineage != lineage));
        AssertBlocked(4, 8);
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        AssertBlocked();

        void AssertBlocked(params int[] columns)
        {
            var baked = TileCollisionBaker.Bake(doc, catalogs);
            foreach (var map in (TileCollisionMap[])[baked, editor.Collision])
                Assert.Equal(columns, Enumerable.Range(0, TileRegion.Size).Where(x => map.Get(x, 4, 0) != TileCollisionFlags.None));
        }
    }

    public enum EarlierStep { Tile, Marker, Rename }

    [Theory]
    [InlineData(EarlierStep.Tile)]
    [InlineData(EarlierStep.Marker)]
    [InlineData(EarlierStep.Rename)]
    public void The_question_after_a_failed_step_hands_over_no_region_that_nobody_wrote(EarlierStep earlier)
    {
        RegionCoord[] regions = [.. Enumerable.Range(0, 24).Select(rx => new RegionCoord(rx, 0))];
        var doc = TileWorldTestData.FlatWorld(1, regions);
        var catalogs = TileWorldCatalogs.Greybox();
        var editor = new TileEditingDocument(doc, catalogs);
        var native = TileNativeWorld.Of(doc);
        editor.Execute(earlier switch
        {
            EarlierStep.Tile => new SetTilesCommand(new(70, 4, 1, 1), 0, null, null, null, null, TileSettings.Blocked),
            EarlierStep.Marker => new SetMarkerCommand("gate", 70, 4, 0),
            _ => new GameCommand(d => d.DisplayName = "Renamed"),
        });
        var failure = new InvalidOperationException("The merge failed.");
        editor.Execute(new GameCommand(_ => { }, merge: () => throw failure));

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => editor.Execute(Block(4))));
        long asked = native.HandoversForTests.Count;

        Assert.Equal(TileCollisionFlags.None, TileCollisionBaker.Bake(doc, catalogs).Get(4, 4, 0));
        Assert.NotEqual(asked, native.HandoversForTests.Count);
        // A step without a tile shows no version, so its region can still be due. The failed step left none.
        Assert.InRange(native.HandoversForTests.Regions, 0, 1);
    }

    [Fact]
    public void Several_threads_can_bake_one_quiet_document()
    {
        const int readers = 4, worlds = 40;
        var catalogs = TileWorldCatalogs.Greybox();
        TileWorldDocument[] documents = [.. Enumerable.Range(0, worlds).Select(_ =>
        {
            var doc = TileWorldTestData.FlatWorld(1, Home, East);
            doc.SetSettings(4, 4, 0, TileSettings.Blocked);
            doc.AddObject("wall", TileRegion.Size, 9, 0, 0);
            return doc;
        })];
        Together(readers, worlds, (_, world) =>
        {
            var map = TileCollisionBaker.Bake(documents[world], catalogs);
            TileCollisionBaker.Rebake(map, documents[world], catalogs, Tile, 0);
            Assert.Equal([Home, East], map.Regions);
            Assert.Equal((TileCollisionFlags.Blocked, TileCollisionFlags.WallE), (map.Get(4, 4, 0), map.Get(63, 9, 0)));
        });
    }

    [Theory]
    [InlineData("renderer")]
    [InlineData("save")]
    public void A_bake_and_another_holder_of_a_quiet_document_get_its_objects_whole(string holder)
    {
        const int worlds = 20;
        var catalogs = TileWorldCatalogs.Greybox();
        var alone = CrowdedWorld();
        var flags = Flags(TileCollisionBaker.Bake(alone, catalogs));
        TileWorldDocument[] documents = [.. Enumerable.Range(0, worlds).Select(_ => CrowdedWorld())];
        var maps = new TileCollisionMap[worlds];

        Together(2, worlds, (thread, world) =>
        {
            var native = TileNativeWorld.Of(documents[world]);
            if (thread == 0) maps[world] = TileCollisionBaker.Bake(documents[world], catalogs);
            else if (holder == "save") native.HoldForSave().Dispose();
            else
            {
                Assert.True(native.TryPublishForRenderer(catalogs, out var lease));
                lease.Dispose();
            }
        });

        Assert.All(documents, doc => Assert.Equal(PackedObjects(alone), PackedObjects(doc)));
        Assert.All(documents, doc => Assert.Equal(TileWorldHash.OfWorld(alone), TileWorldHash.OfWorld(doc)));
        Assert.All(maps, map => Assert.Equal(flags, Flags(map)));
    }

    static void Together(int threads, int rounds, Action<int, int> run)
    {
        var failures = new List<Exception>();
        // Not disposed, because a thread that hangs leaves the others waiting at it.
        var start = new Barrier(threads);
        Thread[] running = [.. Enumerable.Range(0, threads).Select(thread => new Thread(() =>
        {
            for (int round = 0; round < rounds; round++)
            {
                start.SignalAndWait();
                try { run(thread, round); }
                catch (Exception error)
                {
                    lock (failures) failures.Add(error);
                }
            }
        }) { IsBackground = true })];
        foreach (var thread in running) thread.Start();
        Assert.True(running.All(thread => thread.Join(TimeSpan.FromSeconds(30))), "A call never ended.");
        Assert.Empty(failures);
    }

    static TileWorldDocument CrowdedWorld()
    {
        var doc = TileWorldTestData.FlatWorld(1, Home, East, new(2, 0), new(0, 1), new(1, 1), new(2, 1));
        foreach (var region in doc.Regions.Values)
            for (int i = 0; i < 300; i++)
                doc.AddObject(i % 2 == 0 ? "tree" : "wall", region.Coord.OriginX + i % 60, region.Coord.OriginZ + i / 60, 0, i % 4);
        return doc;
    }

    static (long, string, int, int, int, int)[] PackedObjects(TileWorldDocument doc) =>
        [.. doc.Regions.Values.SelectMany(region =>
        {
            var read = new TileRegion(region.Coord, doc.PlaneCount);
            TileLoadedRows.Load(read, region.ObjectRows.Lend(new TileRowWriter()), null);
            return read.Objects.Select(item => (item.Id, item.ArchetypeId, item.X, item.Z, item.Plane, item.Rotation));
        })];

    static TileCollisionFlags[] Flags(TileCollisionMap map) =>
        [.. map.Regions.SelectMany(region => Enumerable.Range(0, TileRegion.TileCount)
            .Select(tile => map.Get(region.OriginX + tile % TileRegion.Size, region.OriginZ + tile / TileRegion.Size, 0)))];

    static SetTilesCommand Block(int x) => new(new(x, 4, 1, 1), 0, null, null, null, null, TileSettings.Blocked);

    sealed class GameCommand(Action<TileWorldDocument> apply, Action? merge = null) : TileCommandBase("Game command")
    {
        public override void Apply(TileWorldDocument doc) => apply(doc);
        public override void Revert(TileWorldDocument doc) { }

        public override bool TryMerge(ITileCommand next)
        {
            merge?.Invoke();
            return false;
        }
    }
}
