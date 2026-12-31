using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The table of the regions of a collision map, which one thread writes while others read it.</summary>
[Collection("AllocSensitive")]
public sealed class TileCollisionRegionsTests
{
    [Fact]
    public void Any_mix_of_writes_keeps_the_regions_and_the_order_of_a_dictionary()
    {
        var random = new Random(2503);
        var map = new TileCollisionMap(1);
        Dictionary<RegionCoord, TileCollisionFlags> expected = [];
        RegionCoord[] all = [.. Enumerable.Range(0, 49).Select(i => new RegionCoord(i % 7 - 3, i / 7 - 3))];
        for (int i = 1; i <= 600; i++)
        {
            RegionCoord region = all[random.Next(all.Length)];
            if (expected.Remove(region)) map.RemoveRegion(region);
            else
            {
                expected.Add(region, (TileCollisionFlags)i);
                map.EnsureRegion(region);
                map.Or(region.OriginX, region.OriginZ, 0, (TileCollisionFlags)i);
            }

            Assert.Equal(expected.Keys, map.Regions);
            Assert.Equal(expected.Count, map.Regions.Count);
            Assert.All(all, at => Assert.Equal(expected.GetValueOrDefault(at, TileCollisionFlags.Blocked),
                map.Get(at.OriginX, at.OriginZ, 0)));
        }
    }

    [Fact]
    public void A_reader_on_a_region_that_leaves_still_reaches_those_behind_it()
    {
        var map = new TileCollisionMap(1);
        map.EnsureRegion(default);
        TileNativeBlock flags = map.Block(default)!;
        RegionCoord[] all = [.. Enumerable.Range(0, 64).Select(i => new RegionCoord(i % 8, i / 8))];
        var table = new TileCollisionRegions();
        table.Apply(table.Prepare([.. all.Select(region => new TileCollisionChange(region, flags))]));
        AssertNothingMoves(() => table.Apply(table.Prepare([new(new(-1, -1), flags)])));
        int reached = 0;
        foreach (RegionCoord leaving in all)
        {
            var standing = table.Find(leaving)!;
            RegionCoord[] behind = [.. Behind(standing)];
            reached += behind.Length;

            TileCollisionChange[] change = [new(leaving, null)];
            var (leave, back) = (table.Prepare(change), table.PrepareReturn(change));
            table.Apply(leave);
            Assert.Null(table.Find(leaving));
            table.Apply(back);

            Assert.NotSame(standing, table.Find(leaving));
            Assert.Equal(behind, Behind(standing));
        }
        Assert.NotEqual(0, reached);

        // The table held as many regions as it has chains, so one more makes it grow.
        void AssertNothingMoves(Action grow)
        {
            var held = all.Select(region => (Node: table.Find(region)!, Behind: Behind(table.Find(region)!).ToArray())).ToArray();
            grow();
            Assert.All(held, before => Assert.Equal(before.Behind, Behind(before.Node)));
            Assert.All(held, before => Assert.NotSame(before.Node, table.Find(before.Node.Region)));
        }

        static IEnumerable<RegionCoord> Behind(TileCollisionRegions.Node node)
        {
            for (var next = node.Next; next is not null; next = next.Next) yield return next.Region;
        }
    }

    [Fact]
    public async Task Readers_find_every_region_that_stays_while_others_come_and_go()
    {
        const TileCollisionFlags stays = TileCollisionFlags.WallN;
        var map = new TileCollisionMap(1);
        RegionCoord[] staying = [.. Enumerable.Range(0, 5).Select(i => new RegionCoord(i, 0))];
        foreach (RegionCoord region in staying)
        {
            map.EnsureRegion(region);
            map.Or(region.OriginX, 0, 0, stays);
        }
        using var ready = new CountdownEvent(2);
        using var written = new CancellationTokenSource();
        Task<int>[] readers = [.. Enumerable.Range(0, 2).Select(_ => Task.Factory.StartNew(Read, TaskCreationOptions.LongRunning))];
        ready.Wait();
        for (int round = 0; round < 20; round++)
        {
            for (int i = 0; i < 40; i++) map.EnsureRegion(new(i, 1 + round));
            for (int i = 0; i < 40; i++) map.RemoveRegion(new(i, 1 + round));
        }
        written.Cancel();

        Assert.All(await Task.WhenAll(readers), wrong => Assert.Equal(0, wrong));

        int Read()
        {
            int wrong = 0;
            ready.Signal();
            do
            {
                foreach (RegionCoord region in staying)
                    if (map.Get(region.OriginX, 0, 0) != stays) wrong++;
                if (map.Regions.Intersect(staying).Count() != staying.Length) wrong++;
            }
            while (!written.IsCancellationRequested);
            return wrong;
        }
    }

    /// <summary>The first wait of a lock needs memory. A failure there may not leave C++ with other regions than C#.</summary>
    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("exchange")]
    public void A_writer_that_cannot_wait_for_a_walk_changes_neither_side(string write)
    {
        RegionCoord held = default, added = new(1, 0);
        var catalogs = TileWorldCatalogs.Greybox();
        var map = TileCollisionBaker.Bake(TileWorldTestData.FlatWorld(1, held), catalogs);
        using var edit = TileBakeAdapter.Stage(TileWorldTestData.FlatWorld(1, held, added), catalogs, map, [(added.Rect, 0)])!;
        Action change = write switch
        {
            "add" => () => map.EnsureRegion(added),
            "remove" => () => map.RemoveRegion(held),
            _ => edit.Exchange,
        };
        Exception? failure = null;
        var writer = new Thread(() => failure = Record.Exception(change));
        using (map.HoldRegions())
        {
            writer.Start();
            writer.Interrupt();
            writer.Join();
        }

        Assert.IsType<ThreadInterruptedException>(failure);
        AssertHolds(held, true);
        AssertHolds(added, false);
        change();
        AssertHolds(held, write != "remove");
        AssertHolds(added, write != "remove");

        void AssertHolds(RegionCoord region, bool expected)
        {
            Assert.Equal(expected, map.HasRegion(region));
            Assert.Equal(expected, TileCollision.CanStand(map, region.OriginX, 0, 0));
        }
    }

    [Fact]
    public void One_region_costs_the_same_memory_however_many_are_loaded()
    {
        Measure(64);
        Assert.Equal(Measure(64), Measure(2_048));

        static long Measure(int loaded)
        {
            var map = new TileCollisionMap(1);
            for (int i = 0; i < loaded; i++) map.EnsureRegion(new(i % 64, i / 64));
            Swap();
            long start = GC.GetAllocatedBytesForCurrentThread();
            Swap();
            return GC.GetAllocatedBytesForCurrentThread() - start;

            void Swap()
            {
                map.EnsureRegion(new(-1, -1));
                map.RemoveRegion(new(-1, -1));
            }
        }
    }
}
