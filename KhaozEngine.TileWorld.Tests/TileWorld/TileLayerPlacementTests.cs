using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileLayerPlacementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALayerAlreadyPlacedIdentifiesItsOriginalSlot(bool attached)
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        var region = document.GetOrCreateRegion(new RegionCoord(2, -1));
        var source = attached ? region.Plane(1) : new TilePlaneData();
        var layer = new TileLayer<ushort>(TileRegion.TileCount);
        source.Underlay = layer;
        var target = region.Plane(0);
        var original = target.Overlay = new(TileRegion.TileCount);
        ulong before = document.Now;

        var refusal = Assert.Throws<TileWorldException>(() => target.Overlay = layer);
        Assert.Equal(TileWorldRefusal.LayerAlreadyPlaced, refusal.Reason);
        Assert.Equal("underlay", refusal.LayerName);
        Assert.Equal(attached ? region.Coord : (RegionCoord?)null, refusal.Region);
        Assert.Equal(attached ? 1 : (int?)null, refusal.Plane);
        Assert.Same(layer, source.Underlay);
        Assert.Same(original, target.Overlay);
        Assert.Equal(before, document.Now);
    }

    [Fact]
    public void APlaneAlreadyPlacedIdentifiesItsOriginalSlot()
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        var source = document.GetOrCreateRegion(new RegionCoord(2, -1));
        var target = document.GetOrCreateRegion(default);
        var placed = source.Plane(1);
        var original = target.Plane(0);
        ulong before = document.Now;

        var refusal = Assert.Throws<TileWorldException>(() => target.Planes[0] = placed);
        Assert.Equal(TileWorldRefusal.PlaneAlreadyPlaced, refusal.Reason);
        Assert.Equal(source.Coord, refusal.Region);
        Assert.Equal(1, refusal.Plane);
        Assert.Same(placed, source.Plane(1));
        Assert.Same(original, target.Plane(0));
        Assert.Equal(before, document.Now);
    }

    [Fact]
    public void ReusingTheSameLayerOrPlaneInItsOwnSlotLeavesTheClockAlone()
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        var plane = region.Plane(0);
        var layer = plane.Heights = new(TileRegion.TileCount);
        var before = (document.Now, region.ChangedAt, region.EditedAt);

        plane.Heights = layer;
        Assert.Equal(before, (document.Now, region.ChangedAt, region.EditedAt));
        region.Planes[0] = plane;
        Assert.Equal(before, (document.Now, region.ChangedAt, region.EditedAt));
    }

    [Fact]
    public void ReplacingAndClearingLayersCountAsEditsAndFreeThePreviousLayer()
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        var plane = region.Plane(0);
        var original = plane.Heights = new(TileRegion.TileCount);
        ulong before = document.Now;

        var replacement = plane.Heights = new(TileRegion.TileCount);
        Assert.Equal((before + 1, before + 1, before + 1), (document.Now, region.ChangedAt, region.EditedAt));
        var free = new TilePlaneData { Heights = original };
        Assert.Same(original, free.Heights);

        plane.Heights = null;
        Assert.Equal((before + 2, before + 2, before + 2), (document.Now, region.ChangedAt, region.EditedAt));
        free.Heights = replacement;
        Assert.Same(replacement, free.Heights);
    }

    [Fact]
    public void ReplacingAPlaneCountsAsAnEditAndFreesThePreviousPlane()
    {
        var document = new TileWorldDocument();
        var source = document.GetOrCreateRegion(default);
        var target = document.GetOrCreateRegion(new RegionCoord(0, 1));
        var old = source.Plane(0);
        ulong before = document.Now;

        var replacement = source.Planes[0] = new();
        Assert.Equal((before + 1, before + 1, before + 1), (document.Now, source.ChangedAt, source.EditedAt));
        target.Planes[1] = old;
        Assert.Same(old, target.Plane(1));
        Assert.Same(replacement, source.Plane(0));
        Assert.Equal((before + 2, before + 2, before + 2), (document.Now, target.ChangedAt, target.EditedAt));
    }

    [Fact]
    public void APlaneCopyCanBePlacedAndWrittenOnEitherSide()
    {
        var document = new TileWorldDocument();
        var source = document.GetOrCreateRegion(default);
        var target = document.GetOrCreateRegion(new RegionCoord(0, 1));
        document.SetUnderlay(0, 0, 0, 7);
        target.Dirty = false;
        var original = source.Plane(0);
        var copy = target.Planes[0] = original.Copy();
        ulong before = document.Now;

        original.Underlay![0] = 8;
        Assert.Equal((8, 7), (original.Underlay[0], copy.Underlay![0]));
        Assert.Equal((before + 1, before + 1, before), (document.Now, source.EditedAt, target.EditedAt));

        copy.Underlay[0] = 9;
        Assert.Equal((8, 9), (original.Underlay[0], copy.Underlay[0]));
        Assert.Equal((before + 2, before + 1, before + 2), (document.Now, source.EditedAt, target.EditedAt));

        original.Underlay[0] = 10;
        Assert.Equal(10, original.Underlay[0]);
        Assert.Equal(before + 2, document.Now);
        Assert.False(target.Dirty);
    }
}
