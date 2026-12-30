using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.TileWorld.TileWorldChangeTests;

namespace KhaozEngine.Tests.TileWorld;

[Collection("AllocSensitive")]
public sealed class TileRollbackRepairTests
{
    public enum Part { Tile, Object, Marker, Region, Header, Foliage, Return, ManyRegions, ManyMarkers, ManyArrivals, ManyReplaced, ManyFromTheOuterStep }

    [NativeTheory]
    [InlineData(Part.Tile)]
    [InlineData(Part.Object)]
    [InlineData(Part.Marker)]
    [InlineData(Part.Region)]
    [InlineData(Part.Header)]
    [InlineData(Part.Foliage)]
    [InlineData(Part.Return)]
    [InlineData(Part.ManyRegions)]
    [InlineData(Part.ManyMarkers)]
    [InlineData(Part.ManyArrivals)]
    [InlineData(Part.ManyReplaced)]
    [InlineData(Part.ManyFromTheOuterStep)]
    public void DiscardingAStepDoesNotAllocate(Part part)
    {
        BeginChangedStep().Dispose();
        var step = BeginChangedStep();
        long bytes = AllocationMeasurement.Measure("Discard an unkept tile world step", step.Dispose);
        Assert.Equal(0, bytes);

        TileWorldStep BeginChangedStep()
        {
            if (part == Part.Return) return BeginReturn();
            var world = new TileWorldDocument();
            world.GetOrCreateRegion(default);
            world.SetUnderlay(0, 0, 0, 1);
            long id = world.AddObject("tree", 2, 2, 0, 0, ["old"]).Id;
            world.SetMarker("gate", 1, 1, 0, ["old"]);
            world.DisplayName = "before";
            world.SetFoliageLayer(Foliage("first", 1));
            const int many = 100;
            var others = Marked(1, part >= Part.ManyRegions ? many : 0);
            var later = Marked(1 + many, part is Part.ManyArrivals or Part.ManyFromTheOuterStep ? 2 * many : 0);
            foreach (var region in others)
            {
                world.AttachRegion(region);
                world.FindMarker("gate");
            }
            var edit = TileWorldStep.Begin(world);
            switch (part)
            {
                case Part.ManyRegions or Part.ManyArrivals:
                    foreach (var region in others) region.Plane(0).UnderlayOrAlloc()[1] = 2;
                    world.FindMarker("gate");
                    foreach (var region in later) world.AttachRegion(region);
                    break;
                case Part.ManyMarkers:
                    foreach (var region in others)
                    {
                        region.Markers[0].Name += " new";
                        world.FindMarker("gate");
                    }
                    break;
                case Part.ManyReplaced:
                    foreach (var region in others) world.DeleteRegion(region.Coord);
                    world.GetOrCreateRegion(new(0, 1));
                    world.SetMarker("new", 1, TileRegion.Size + 1, 0);
                    break;
                case Part.ManyFromTheOuterStep:
                    foreach (var region in later) world.AttachRegion(region);
                    world.FindMarker("gate");
                    edit = TileWorldStep.Begin(world);
                    foreach (var region in later) world.DeleteRegion(region.Coord);
                    break;
                case Part.Tile: world.SetUnderlay(0, 0, 0, 4); break;
                case Part.Object: world.RemoveObject(id); break;
                case Part.Marker: world.RemoveMarker("gate"); break;
                case Part.Region:
                    world.GetOrCreateRegion(new(1, 0));
                    world.SetUnderlay(TileRegion.Size, 0, 0, 2);
                    break;
                case Part.Header: world.CatalogPaths.Add("new.json"); break;
                case Part.Foliage: world.RemoveFoliageLayer("first"); break;
            }
            return edit;
        }

        // One of two departed regions that hold the same object id comes back.
        static TileWorldStep BeginReturn()
        {
            using var tmp = new TempDir();
            string home = tmp.Sub("home");
            var east = new RegionCoord(1, 0);
            var made = TileWorldTestData.FlatWorld(1, default, east);
            long id = made.AddObject("tree", 1, 1, 0, 0).Id;
            made.GetRegion(east)!.Objects.Add(new() { Id = id, ArchetypeId = "tree", X = TileRegion.Size + 1, Z = 1 });
            TileWorldFile.Save(made, home);
            var source = TileWorldSource.Open(home);
            source.EnsureLoaded(default(RegionCoord));
            source.EnsureLoaded(east);
            TileWorldStep.Begin(source.Document).Dispose();
            source.Unload(default);
            source.Unload(east);
            var edit = TileWorldStep.Begin(source.Document);
            source.EnsureLoaded(east);
            return edit;
        }

        static TileRegion[] Marked(int from, int count) => Enumerable.Range(from, count).Select(i =>
        {
            var region = new TileRegion(new(i, 0), new TileWorldDocument().PlaneCount);
            region.Markers.Add(new() { Name = "m" + i, X = i * TileRegion.Size + 2, Z = 2 });
            return region;
        }).ToArray();
    }

    [NativeFact]
    public void RollbackAfterSecondTrimReservationFailsKeepsBothHeldLayers()
    {
        var world = new TileWorldDocument();
        var region = world.GetOrCreateRegion(default);
        var plane = region.Plane(0);
        var underlay = plane.UnderlayOrAlloc();
        var overlay = plane.OverlayOrAlloc();
        using (TileWorldStep.Begin(world))
        {
            TileRollbackItems.FailLayerReservationForTests(2);
            try { Assert.Throws<OutOfMemoryException>(region.Trim); }
            finally { TileRollbackItems.FailLayerReservationForTests(0); }
        }
        Assert.Same(underlay, plane.Underlay);
        Assert.Same(overlay, plane.Overlay);
        region.Trim();
        Assert.Null(plane.Underlay);
        Assert.Null(plane.Overlay);
    }
}
