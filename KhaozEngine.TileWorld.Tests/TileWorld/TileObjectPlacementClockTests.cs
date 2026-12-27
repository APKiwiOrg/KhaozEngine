using System;
using System.Reflection;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileObjectPlacementClockTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnObjectCanOccupyOnlyOneRegionList(bool anotherWorld)
    {
        var sourceWorld = new TileWorldDocument();
        var targetWorld = anotherWorld ? new TileWorldDocument() : sourceWorld;
        var source = sourceWorld.GetOrCreateRegion(new RegionCoord(2, 1));
        var target = targetWorld.GetOrCreateRegion(default);
        var item = new TileObject { Id = 19 };
        source.Objects.Add(item);

        var refusal = Assert.Throws<TileWorldException>(() => target.Objects.Add(item));
        Assert.Equal(TileWorldRefusal.ObjectAlreadyPlaced, refusal.Reason);
        Assert.Equal((item.Id, source.Coord), (refusal.ObjectId, refusal.Region));
        Assert.Same(item, Assert.Single(source.Objects));
        Assert.Empty(target.Objects);
    }

    [Fact]
    public void MarkerPlacementUsesReferenceIdentity()
    {
        var source = new TileRegion(new RegionCoord(2, 1), 1);
        var target = new TileRegion(default, 1);
        var marker = new TileMarker { Name = "gate" };
        source.Markers.Add(marker);
        var distinct = new TileMarker { Name = marker.Name };
        target.Markers.Add(distinct);

        var refusal = Assert.Throws<TileWorldException>(() => target.Markers.Add(marker));
        Assert.Equal(TileWorldRefusal.MarkerAlreadyPlaced, refusal.Reason);
        Assert.Equal((marker.Name, source.Coord), (refusal.MarkerName, refusal.Region));
        Assert.Same(distinct, Assert.Single(target.Markers));
        Assert.True(source.Markers.Remove(marker));
        target.Markers.Add(marker);
        Assert.Same(marker, target.Markers[1]);
    }

    [Fact]
    public void ADuplicateInABatchLeavesTheEntireBatchUnplaced()
    {
        var document = new TileWorldDocument();
        var target = document.GetOrCreateRegion(default);
        var other = document.GetOrCreateRegion(new RegionCoord(1, 0));
        var first = new TileObject { Id = 10 };
        var duplicate = new TileObject { Id = 20 };
        target.ObjectRows.Mark();
        ulong before = document.Now;

        var refusal = Assert.Throws<TileWorldException>(() => target.Objects.AddRange([first, duplicate, duplicate]));
        Assert.Equal(TileWorldRefusal.ObjectAlreadyPlaced, refusal.Reason);
        Assert.Equal((duplicate.Id, target.Coord), (refusal.ObjectId, refusal.Region));
        Assert.Empty(target.Objects);
        Assert.Equal(before, document.Now);
        other.Objects.AddRange([first, duplicate]);
        Assert.Equal(new[] { first, duplicate }, other.Objects);
    }

    [Fact]
    public void RemovingAnObjectFreesItAndStopsItsWritesReachingTheOldRegion()
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        var item = document.AddObject("crate", 0, 0, 0, 0, ["old"]);
        region.ObjectRows.Mark();
        ulong beforeRemoval = document.Now;
        Assert.True(document.RemoveObject(item.Id));
        Assert.Equal(beforeRemoval + 1, region.EditedAt);
        region.ObjectRows.Mark();
        ulong before = document.Now;

        item.X = 1;
        item.Tags!.Add("new");
        Assert.Equal(before, document.Now);

        region.Objects.Add(item);
        Assert.Same(item, Assert.Single(region.Objects));
        Assert.Equal(before + 1, document.Now);
    }

    public static TheoryData<bool, string> PublicProperties
    {
        get
        {
            var cases = new TheoryData<bool, string>();
            foreach (var pair in new[] { (false, typeof(TileObject)), (true, typeof(TileMarker)) })
                foreach (var property in pair.Item2.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    if (property.SetMethod?.IsPublic == true) cases.Add(pair.Item1, property.Name);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(PublicProperties))]
    public void EachPublicSetterReachesTheMarkedRegion(bool marker, string name)
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        object item = Place(region, marker);
        var property = item.GetType().GetProperty(name)!;
        region.ObjectRows.Mark();
        region.MarkerRows.Mark();
        region.Dirty = false;
        ulong before = document.Now;

        object? value = name == nameof(TileObject.Tags) ? TileList.Create<string>(["new"]) : property.GetValue(item);
        property.SetValue(item, value);

        Assert.Equal((before + 1, before + 1, before + 1), (document.Now, region.ChangedAt, region.EditedAt));
        Assert.False(region.Dirty);
    }

    [Theory]
    [MemberData(nameof(PublicProperties))]
    public void CopyKeepsEveryPublicValueWithIndependentTags(bool marker, string name)
    {
        var source = new TileRegion(default, 1);
        var target = new TileRegion(default, 1);
        object item = Place(source, marker);
        var property = item.GetType().GetProperty(name)!;
        object expected = property.PropertyType == typeof(string) ? "authored" :
            property.PropertyType == typeof(long) ? (object)27L :
            property.PropertyType == typeof(int) ? 3 :
            property.PropertyType == typeof(TileList<string>) ? TileList.Create<string>(["first", null!, "last"]) :
            throw new InvalidOperationException($"Supply a copy test value for {property.PropertyType}.");
        property.SetValue(item, expected);

        object copy;
        if (item is TileMarker placedMarker)
        {
            var result = placedMarker.Copy();
            target.Markers.Add(result);
            copy = result;
        }
        else
        {
            var result = ((TileObject)item).Copy();
            target.Objects.Add(result);
            copy = result;
        }

        if (expected is TileList<string> tags)
        {
            var copiedTags = Assert.IsType<TileList<string>>(property.GetValue(copy));
            Assert.NotSame(tags, copiedTags);
            Assert.Equal(tags.ToArray(), copiedTags.ToArray());
            copiedTags.RemoveAt(0);
            Assert.Equal("first", tags[0]);
        }
        else Assert.Equal(expected, property.GetValue(copy));
    }

    [Fact]
    public void BorrowingAnotherItemsTagsCopiesThemAndReassignmentKeepsTheOwners()
    {
        var document = new TileWorldDocument();
        var first = document.GetOrCreateRegion(default);
        var second = document.GetOrCreateRegion(new RegionCoord(1, 0));
        var source = new TileObject { Tags = ["shared"] };
        var target = new TileObject { Tags = ["old"] };
        first.Objects.Add(source);
        second.Objects.Add(target);
        var retired = target.Tags!;
        second.ObjectRows.Mark();
        ulong before = document.Now;

        target.Tags = retired;
        Assert.Equal(before, document.Now);
        target.Tags = source.Tags;
        Assert.Equal(before + 1, second.EditedAt);
        Assert.Equal("old", Assert.Single(retired));
        Assert.NotSame(source.Tags, target.Tags);
        first.ObjectRows.Mark();
        second.ObjectRows.Mark();
        ulong targetEdit = second.EditedAt;
        before = document.Now;
        retired.Add("still free");
        Assert.Equal(before, document.Now);
        source.Tags!.Add("only here");
        Assert.Equal(before + 1, first.EditedAt);
        Assert.Equal(targetEdit, second.EditedAt);
        Assert.Equal("shared", Assert.Single(target.Tags!));

        var gate = new TileMarker { Tags = target.Tags };
        second.Markers.Add(gate);
        first.ObjectRows.Mark();
        second.MarkerRows.Mark();
        var edits = (first.EditedAt, document.Now);
        gate.Tags!.Add("of the marker");
        Assert.Equal((edits.EditedAt, edits.Now + 1), (first.EditedAt, second.EditedAt));
        Assert.Equal("shared", Assert.Single(target.Tags!));
        target.Tags!.Add("of the borrower");
        Assert.Equal((edits.EditedAt, edits.Now + 2), (first.EditedAt, second.EditedAt));
    }

    [Fact]
    public void ReplacingAnItemWithItselfAndRemovingAnAbsentNameLeaveTheClockAlone()
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        var item = document.AddObject("crate", 0, 0, 0, 0);
        var marker = document.SetMarker("entrance", 0, 0, 0);
        region.ObjectRows.Mark();
        region.MarkerRows.Mark();
        ulong before = document.Now;

        region.Objects[0] = item;
        region.Markers[0] = marker;
        Assert.False(document.RemoveMarker("absent"));
        Assert.Equal(before, document.Now);
    }

    private static object Place(TileRegion region, bool marker)
    {
        if (marker)
        {
            var item = new TileMarker();
            region.Markers.Add(item);
            return item;
        }
        var placed = new TileObject();
        region.Objects.Add(placed);
        return placed;
    }
}
