using System;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.TileWorld.TileWorldChangeTests;

namespace KhaozEngine.Tests.TileWorld;

[Collection("AllocSensitive")]
public sealed class TileRollbackRepairTests
{
    public enum Part { Tile, Object, Marker, Region, Header, Foliage }

    [NativeTheory]
    [InlineData(Part.Tile)]
    [InlineData(Part.Object)]
    [InlineData(Part.Marker)]
    [InlineData(Part.Region)]
    [InlineData(Part.Header)]
    [InlineData(Part.Foliage)]
    public void DiscardingAStepDoesNotAllocate(Part part)
    {
        BeginChangedStep().Dispose();
        var step = BeginChangedStep();
        long bytes = AllocationMeasurement.Measure("Discard an unkept tile world step", step.Dispose);
        Assert.Equal(0, bytes);

        TileWorldStep BeginChangedStep()
        {
            var world = new TileWorldDocument();
            world.GetOrCreateRegion(default);
            world.SetUnderlay(0, 0, 0, 1);
            long id = world.AddObject("tree", 2, 2, 0, 0, ["old"]).Id;
            world.SetMarker("gate", 1, 1, 0, ["old"]);
            world.DisplayName = "before";
            world.SetFoliageLayer(Foliage("first", 1));
            var edit = TileWorldStep.Begin(world);
            switch (part)
            {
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
