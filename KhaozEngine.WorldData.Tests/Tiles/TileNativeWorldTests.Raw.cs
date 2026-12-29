using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileNativeWorldTests
{
    [NativeFact]
    public void RawHeaderAndDuplicateObjectRowsSurviveReadback()
    {
        var doc = new TileWorldDocument { PlaneCount = 1, TileSize = -0f };
        var region = doc.GetOrCreateRegion(Home);
        region.Objects.Add(new() { Id = 9, ArchetypeId = "oak", X = Home.OriginX + 17, Rotation = 5, Tags = [] });
        region.Objects.Add(new() { Id = 9, ArchetypeId = "oak", X = Home.OriginX + 2, Rotation = -1, Tags = [] });

        using var lifetime = TileVersionReads.Open(doc);
        using var held = TileNativeWorld.Of(doc).Publish().Hold();
        var (manifest, loaded) = Manifest(in held);
        Assert.Equal(0x80000000u, BitConverter.SingleToUInt32Bits(manifest.TileSize));
        Assert.Equal((byte)1, Assert.Single(loaded));
        var objects = TileVersionReads.ReadRows(held.ProductLease(out _), Home).Region.Objects;
        Assert.Collection(objects,
            row => Check(row, Home.OriginX + 17, 5),
            row => Check(row, Home.OriginX + 2, -1));

        static void Check(TileObject row, int x, int turn)
        {
            Assert.Equal((9L, x, turn), (row.Id, row.X, row.Rotation));
            Assert.Empty(row.Tags!);
        }
    }

    [NativeTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void PublicationPreservesAuthoredZerosAndNormalizesOnlyTheFile(int planeCount)
    {
        var doc = new TileWorldDocument { Id = "authored-zeros", PlaneCount = planeCount };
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
        string expectedHash = TileWorldHash.OfRegionBytes(TileRegionFile.PreviewCanonical(region));
        var trimmed = new TileWorldDocument { PlaneCount = planeCount };
        var canonicalRegion = trimmed.GetOrCreateRegion(Home);
        if (planeCount > 1) canonicalRegion.Plane(1).HeightsOrAlloc();
        string expectedIdentity = TileWorldHash.OfWorld(trimmed);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            using var hold = shown.Hold();
            Assert.Equal(6 * planeCount, instances.Length);
            Assert.All(instances, Assert.NotNull);
            Assert.All(instances.Zip(Layers()), pair => Assert.Same(pair.First, pair.Second));
            Assert.False(region.Dirty);
            Assert.Equal(expectedRows, TileFormatCorpus.Body(Region(in hold, Home).Region));
            Assert.Equal(expectedHash, PreparedRegionHash(in hold, Home));
            Assert.Equal(expectedIdentity, hold.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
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
        var doc = new TileWorldDocument { Id = "canonical", PlaneCount = 1 };
        var region = doc.GetOrCreateRegion(Home);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 9);
        var item = doc.AddObject("tree", Home.OriginX, Home.OriginZ, 0, 1);
        item.Rotation = 5;
        string expectedHash = TileWorldHash.OfRegionBytes(TileRegionFile.PreviewCanonical(region));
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
            Assert.Equal(expectedHash, PreparedRegionHash(in old, Home));
            Assert.Equal(expectedHash, PreparedRegionHash(in next, Home));
            Assert.Same(updated, world.Ask());
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(0x80000000u, 0u, false)]
    [InlineData(0x7fc00123u, 0x7fc00124u, false)]
    [InlineData(0x80000000u, 0u, true)]
    public void CatalogComparisonKeepsDistinctRawFloatBits(uint before, uint after, bool feather)
    {
        var catalogs = TileProductFixture.Catalogs();
        var edge = new GroundMaterialFeather();
        catalogs.Material(9)!.Feather = edge;
        var oak = catalogs.Archetype("oak")!;
        Write(before);
        var world = TileNativeWorld.Of(new TileWorldDocument());
        try
        {
            var shown = world.Publish(catalogs);
            using var old = shown.Hold();
            Write(after);
            var changed = world.Ask(catalogs);
            Assert.NotEqual(shown.Binding, changed.Binding);
            using var next = changed.Hold();
            Assert.Equal(before, Bits(Catalog(in old)));
            Assert.Equal(after, Bits(Catalog(in next)));
        }
        finally { world.End(); }

        void Write(uint bits)
        {
            float value = BitConverter.UInt32BitsToSingle(bits);
            if (feather) edge.WidthMetres = value;
            else oak.YawOffsetDegrees = value;
        }

        uint Bits(TileCatalogRows rows) => BitConverter.SingleToUInt32Bits(feather
            ? rows.Materials.Single(row => row.Key == 9).Value.Feather!.WidthMetres!.Value
            : Assert.Single(rows.Archetypes).Value.YawOffsetDegrees);
    }

    [NativeFact]
    public void DisplayNameKeepsUnpairedCodeUnitsThroughEditAndReturn()
    {
        var doc = new TileWorldDocument { DisplayName = "\ud800" };
        var world = TileNativeWorld.Of(doc);
        try
        {
            using var before = world.Publish().Hold();
            doc.DisplayName = "\ufffd";
            using var changed = world.Publish().Hold();
            doc.DisplayName = "\ud800";
            using var restored = world.Publish().Hold();
            Assert.Equal("\ud800", Manifest(in before).Manifest.DisplayName);
            Assert.Equal("\ufffd", Manifest(in changed).Manifest.DisplayName);
            Assert.Equal("\ud800", Manifest(in restored).Manifest.DisplayName);
        }
        finally { world.End(); }
    }
}
