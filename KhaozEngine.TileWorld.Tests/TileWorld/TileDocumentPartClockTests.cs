using System;
using System.Reflection;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileDocumentPartClockTests
{
    public static TheoryData<string> PublicHeaderProperties
    {
        get
        {
            var properties = new TheoryData<string>();
            foreach (var property in typeof(TileWorldDocument).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (property.SetMethod?.IsPublic == true) properties.Add(property.Name);
            return properties;
        }
    }

    [Theory]
    [MemberData(nameof(PublicHeaderProperties))]
    public void EveryPublicSetterCountsEvenAnEqualHeaderValue(string name)
    {
        var document = new TileWorldDocument();
        var property = typeof(TileWorldDocument).GetProperty(name)!;
        ulong before = document.Now;
        property.SetValue(document, property.GetValue(document));
        AssertPart(document, before, TileWorldPart.Header);
    }

    [Fact]
    public void CatalogPathWritesCountButAnEmptyOperationDoesNot()
    {
        var document = new TileWorldDocument();
        ulong before = document.Now;
        document.CatalogPaths.AddRange([]);
        Assert.Equal(before, document.Now);
        document.CatalogPaths.Add(null!);
        Assert.Null(Assert.Single(document.CatalogPaths));
        AssertPart(document, before, TileWorldPart.Header);
        before = document.Now;
        document.CatalogPaths.Clear();
        AssertPart(document, before, TileWorldPart.Header);
    }

    [Fact]
    public void AddingAnObjectCountsTheAllocatorAndItsMarkedRegion()
    {
        var document = new TileWorldDocument();
        var region = document.GetOrCreateRegion(default);
        region.ObjectRows.Mark();
        ulong before = document.Now;

        document.AddObject("crate", 0, 0, 0, 0);

        ulong header = document.ChangedAt(TileWorldPart.Header);
        Assert.Equal(before + 2, document.Now);
        Assert.True(header > before && region.EditedAt > before && header != region.EditedAt);
    }

    [Fact]
    public void FoliageWritesAndLoadedRowsHaveTheirOwnTime()
    {
        var layer = new TileFoliageLayer("grass", 0, 0, 0, 1, 1, 1, [1], 1, 1, 1, 1, 0, [new("grass", 1)], allowedUnderlays: [1]);
        var document = new TileWorldDocument();
        ulong before = document.Now;
        document.SetFoliageLayer(layer);
        AssertPart(document, before, TileWorldPart.Foliage);
        before = document.Now;
        document.SetFoliageLayer(layer);
        AssertPart(document, before, TileWorldPart.Foliage);
        before = document.Now;
        Assert.True(document.RemoveFoliageLayer(layer.Id));
        AssertPart(document, before, TileWorldPart.Foliage);
        before = document.Now;
        Assert.False(document.RemoveFoliageLayer(layer.Id));
        document.AttachFoliageRows([]);
        Assert.Equal(before, document.Now);
        document.AttachFoliageRows([TileWorldFile.FoliageToDto(layer)]);
        AssertPart(document, before, TileWorldPart.Foliage);
    }

    [Fact]
    public void SettingClearanceCountsOnlyItsOwnPart()
    {
        var document = new TileWorldDocument();
        ulong before = document.Now;
        document.SetClearance(null);
        AssertPart(document, before, TileWorldPart.Clearance);
    }

    [Fact]
    public void TheSourceRecordsIndexChangesAndLeavesIdenticalRowsAlone()
    {
        using var files = new TempDir();
        string path = files.Sub("world");
        TileRegionDepartureTests.SaveMarkedWorld(path);
        var source = TileWorldSource.Open(path);
        var document = source.Document;
        ulong original = document.ChangedAt(TileWorldPart.Index);
        Assert.Equal(document.Now, original);
        Assert.NotNull(source.EnsureLoaded(default(RegionCoord)));
        Assert.True(source.Unload(default));
        Assert.Equal(original, document.ChangedAt(TileWorldPart.Index));

        Assert.NotNull(source.EnsureLoaded(default(RegionCoord)));
        document.SetMarker("gate", 1, 0, 0);
        TileWorldFile.Save(document, path);
        ulong header = document.ChangedAt(TileWorldPart.Header);
        ulong savedIndex = document.ChangedAt(TileWorldPart.Index);
        Assert.True(savedIndex > original);
        Assert.True(source.Unload(default));
        Assert.Equal(savedIndex, document.ChangedAt(TileWorldPart.Index));
        Assert.Equal(1, source.FindMarker("gate")!.X);
        Assert.True(document.DeleteRegion(default));
        Assert.Equal((header, 0UL, 0UL, document.Now), (document.ChangedAt(TileWorldPart.Header),
            document.ChangedAt(TileWorldPart.Foliage), document.ChangedAt(TileWorldPart.Clearance), document.ChangedAt(TileWorldPart.Index)));
        Assert.Null(source.FindMarker("gate"));
    }

    [Fact]
    public void ARefusedUnloadKeepsTheResidentLayersAndSourceIndex()
    {
        using var files = new TempDir();
        string path = files.Sub("world");
        TileRegionDepartureTests.SaveMarkedWorld(path);
        var source = TileWorldSource.Open(path);
        var document = source.Document;
        var region = source.EnsureLoaded(default(RegionCoord))!;
        var zero = region.Plane(0).HeightsOrAlloc();
        var marker = Assert.Single(region.Markers);
        marker.Name = null!;
        var before = (document.Now, region.EditedAt, document.ChangedAt(TileWorldPart.Index));

        var refusal = Assert.Throws<TileWorldException>(() => source.Unload(default));
        Assert.Equal(TileWorldRefusal.RegionDirty, refusal.Reason);
        Assert.Equal(region.Coord, refusal.Region);

        Assert.Same(region, document.GetRegion(default));
        Assert.Same(zero, region.Plane(0).Heights);
        Assert.Equal(before, (document.Now, region.EditedAt, document.ChangedAt(TileWorldPart.Index)));
        Assert.NotNull(source.FindMarker("gate"));
        marker.Name = "gate";
        TileWorldFile.Save(document, path);
        Assert.True(source.Unload(default));
        Assert.Same(zero, region.Plane(0).Heights);
    }

    private static void AssertPart(TileWorldDocument document, ulong before, TileWorldPart part)
    {
        Assert.Equal(before + 1, document.Now);
        Assert.Equal(document.Now, document.ChangedAt(part));
        foreach (var other in Enum.GetValues<TileWorldPart>())
            if (other != part) Assert.Equal(0UL, document.ChangedAt(other));
    }
}
