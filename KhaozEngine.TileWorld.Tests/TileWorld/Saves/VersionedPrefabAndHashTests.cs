using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Saves;

public sealed class VersionedPrefabAndHashTests
{
    [Fact]
    public async Task Contending_prefab_saves_leave_one_complete_canonical_file()
    {
        using var scratch = new TempDir();
        var a = SaveWorlds.SmallPrefab();
        var b = SaveWorlds.SmallPrefab();
        a.Name = "First";
        b.Name = "Second";
        string fileA = scratch.Sub("first.json"), fileB = scratch.Sub("second.json");
        TilePrefabFile.Save(a, fileA);
        TilePrefabFile.Save(b, fileB);
        string target = scratch.Sub("target.json");
        Task[]? writers = null;
        TilePendingSave.WithVersionWriterForTests(() =>
            writers = [Task.Run(() => TilePrefabFile.Save(a, target)), Task.Run(() => TilePrefabFile.Save(b, target))]);
        await Task.WhenAll(writers!);

        byte[] actual = File.ReadAllBytes(target);
        Assert.True(actual.AsSpan().SequenceEqual(File.ReadAllBytes(fileA)) ||
                    actual.AsSpan().SequenceEqual(File.ReadAllBytes(fileB)));
        Assert.Contains(TilePrefabFile.Load(target).Name, new[] { a.Name, b.Name });
        Assert.Empty(Directory.GetFiles(scratch.Path, ".tilewrite-*.tmp"));
    }

    [Fact]
    public void Canonical_native_hash_preserves_the_public_trim_effect()
    {
        RegionCoord key = new(0, 0);
        var legacy = Region(key);
        var native = Region(key);
        string expected = TileWorldHash.OfRegion(legacy);

        TilePendingSave.WithVersionWriterForTests(() => Assert.Equal(expected, TileWorldHash.OfRegion(native)));

        Assert.Null(native.Plane(0).Overlay);
        Assert.NotNull(native.Plane(1).Heights);
    }

    [Fact]
    public void A_committed_save_preserves_the_held_default_layer_and_omits_it_from_the_file()
    {
        using var scratch = new TempDir();
        string path = scratch.Sub("world");
        TilePendingSave.WithVersionWriterForTests(() =>
        {
            var doc = new TileWorldDocument { Id = "layers" };
            var key = new RegionCoord(0, 0);
            var region = doc.GetOrCreateRegion(key);
            var editing = new TileEditingDocument(doc, SaveWorlds.Catalogs());
            TileWorldFile.Save(doc, path);
            var layer = new TileLayer<ushort>(TileRegion.TileCount);
            region.Plane(0).Overlay = layer;
            doc.SetUnderlay(1, 1, 0, 2);
            Assert.True(editing.IsDirty);

            TileWorldFile.Save(doc, path);

            Assert.Same(layer, region.Plane(0).Overlay);
            Assert.False(editing.IsDirty);
            using var bytes = JsonDocument.Parse(TileWorldFiles.Open(path).ReadRegionFile(key)!);
            Assert.False(bytes.RootElement.GetProperty("planes")[0].TryGetProperty("overlay", out _));
        });
    }

    private static TileRegion Region(RegionCoord coord)
    {
        var region = new TileRegion(coord, 2);
        region.Plane(0).Overlay = new TileLayer<ushort>(TileRegion.TileCount);
        region.Plane(1).Heights = new TileLayer<short>(TileRegion.TileCount);
        region.Markers.Add(new TileMarker { Name = "saved", X = 1, Z = 2, Plane = 1 });
        return region;
    }
}
