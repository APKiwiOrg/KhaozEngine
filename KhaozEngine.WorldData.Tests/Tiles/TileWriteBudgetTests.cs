using System;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileWriteBudgetTests
{
    [NativeTheory]
    [InlineData("jsonTokens")]
    [InlineData("bytes")]
    public void World_limits_refuse_before_rewriting_a_region(string field)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var document = new TileWorldDocument { Id = "original", PlaneCount = 1 };
        document.GetOrCreateRegion(default);
        TileWorldFile.Save(document, fixture.Directory);
        document.SetMarker("pending", 0, 0, 0);
        if (field == "jsonTokens")
            document.AddObject("large tag list", 0, 0, 0, 0, Enumerable.Repeat("", TileWriteBudget.JsonTokens + 1));
        else
            document.DisplayName = new string('\u0001', TileWriteBudget.ManifestBytes / 6 + 1);

        var refusal = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(document, fixture.Directory));

        Assert.Equal(TileWorldRefusal.WorldFileLimitExceeded, refusal.Reason);
        Assert.Equal(field, refusal.Field);
        Assert.Equal(field == "jsonTokens" ? new RegionCoord(0, 0) : (RegionCoord?)null, refusal.Region);
        Assert.Empty(TileWorldFile.Load(fixture.Directory).GetRegion(default)!.Markers);
    }

    [NativeTheory]
    [InlineData("planeCount")]
    [InlineData("footprint")]
    [InlineData("jsonTokens")]
    [InlineData("bytes")]
    public void Prefab_limits_preserve_the_existing_file(string field)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string path = Path.Combine(fixture.Directory, "prefab.json");
        var original = new TilePrefab { Name = "original", Width = 1, Height = 1, PlaneCount = 1, Planes = [null] };
        TilePrefabFile.Save(original, path);
        original.Name = "replacement";
        switch (field)
        {
            case "planeCount":
                original.PlaneCount = TileWriteBudget.Planes + 1;
                original.Planes = Enumerable.Repeat<TilePrefabPlane?>(null, original.PlaneCount).ToList();
                break;
            case "footprint":
                original.Width = TileWriteBudget.PrefabSamples;
                break;
            case "jsonTokens":
                original.Markers.Add(new TilePrefabMarker { Tags = Enumerable.Repeat("", TileWriteBudget.JsonTokens + 1).ToList() });
                break;
            case "bytes":
                original.Name = new string('\u0001', TileWriteBudget.PrefabBytes / 6 + 1);
                break;
        }

        var refusal = Assert.Throws<TileWorldException>(() => TilePrefabFile.Save(original, path));

        if (field == "footprint")
            Assert.Equal(TileWorldRefusal.PrefabFootprintTooLarge, refusal.Reason);
        else
        {
            Assert.Equal(TileWorldRefusal.WorldFileLimitExceeded, refusal.Reason);
            Assert.Equal(field, refusal.Field);
        }
        Assert.Equal("original", TilePrefabFile.Load(path).Name);
    }

    [NativeFact]
    public void A_long_prefab_name_can_be_replaced()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string path = Path.Combine(fixture.Directory, new string('p', 220) + ".json");
        var prefab = new TilePrefab { Name = "first", Width = 1, Height = 1, PlaneCount = 1, Planes = [null] };
        TilePrefabFile.Save(prefab, path);
        prefab.Name = "second";

        TilePrefabFile.Save(prefab, path);

        Assert.Equal("second", TilePrefabFile.Load(path).Name);
        Assert.False(File.Exists(path + ".tmp"));
    }
}
