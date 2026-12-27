using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileNativeWorldTests
{
    [NativeFact]
    public void PublicationPreservesAuthoredZerosAndNormalizesOnlyTheFile()
    {
        var doc = new TileWorldDocument { PlaneCount = 2 };
        var region = doc.GetOrCreateRegion(Home);
        foreach (var plane in region.Planes)
        {
            plane.HeightsOrAlloc();
            plane.UnderlayOrAlloc();
            plane.OverlayOrAlloc();
            plane.OverlayShapeOrAlloc();
            plane.OverlayRotationOrAlloc();
            plane.SettingsOrAlloc();
        }
        region.Dirty = false;
        var instances = Layers();
        var expectedRows = TileFormatCorpus.Body(region);
        var expectedFile = TileRegionFile.PreviewCanonical(region);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            using var hold = shown.Hold();
            Assert.Equal(12, instances.Length);
            Assert.All(instances, Assert.NotNull);
            Assert.All(instances.Zip(Layers()), pair => Assert.Same(pair.First, pair.Second));
            Assert.False(region.Dirty);
            Assert.Equal(expectedRows, TileFormatCorpus.Body(Region(in hold, Home).Region));
            Assert.Equal(expectedFile, RegionFile(in hold, Home));
            Assert.Same(shown, world.Publish());
        }
        finally { world.End(); }

        object?[] Layers() => [.. region.Planes.SelectMany(plane => (object?[])
            [plane.Heights, plane.Underlay, plane.Overlay, plane.OverlayShape, plane.OverlayRotation, plane.Settings])];
    }

    [NativeTheory]
    [InlineData("layer")]
    [InlineData("rotation")]
    [InlineData("tags")]
    public void EqualCanonicalBytesCanHideAChangedBlockOrRawField(string edit)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var region = doc.GetOrCreateRegion(Home);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 9);
        var item = doc.AddObject("tree", Home.OriginX, Home.OriginZ, 0, 1);
        item.Rotation = 5;
        var expectedFile = TileRegionFile.PreviewCanonical(region);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            using var old = shown.Hold();
            var before = Region(in old, Home);
            switch (edit)
            {
                case "layer": region.Plane(0).Underlay = new TileLayer<ushort>(region.Plane(0).Underlay!.ToArray()); break;
                case "rotation": item.Rotation = 1; break;
                case "tags": item.Tags = []; break;
                default: throw new ArgumentOutOfRangeException(nameof(edit));
            }
            var updated = world.Publish();
            using var next = updated.Hold();
            var after = Region(in next, Home);
            Assert.NotEqual(before.Revision, after.Revision);
            Assert.Equal(TileFormatCorpus.Body(region), TileFormatCorpus.Body(after.Region));
            var retained = Assert.Single(Region(in old, Home).Region.Objects);
            Assert.Equal(5, retained.Rotation);
            Assert.Null(retained.Tags);
            Assert.Equal(expectedFile, RegionFile(in old, Home));
            Assert.Equal(expectedFile, RegionFile(in next, Home));
            Assert.Same(updated, world.Ask());
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(0x80000000u, 0u)]
    [InlineData(0x7fc00123u, 0x7fc00124u)]
    public void CatalogComparisonKeepsDistinctRawFloatBits(uint before, uint after)
    {
        var catalogs = TileProductFixture.Catalogs();
        var authored = catalogs.Archetype("oak")!;
        authored.YawOffsetDegrees = BitConverter.UInt32BitsToSingle(before);
        var world = TileNativeWorld.Of(new TileWorldDocument());
        try
        {
            var shown = world.Publish(catalogs);
            using var old = shown.Hold();
            authored.YawOffsetDegrees = BitConverter.UInt32BitsToSingle(after);
            var changed = world.Ask(catalogs);
            Assert.NotEqual(shown.Binding, changed.Binding);
            Assert.Equal(before, BitConverter.SingleToUInt32Bits(Assert.Single(Catalog(in old).Archetypes).Value.YawOffsetDegrees));
            Assert.Equal(after, BitConverter.SingleToUInt32Bits(Assert.Single(Catalog(changed).Archetypes).Value.YawOffsetDegrees));
        }
        finally { world.End(); }
    }
}
