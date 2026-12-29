using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileWriteBudgetTests
{
    [NativeFact]
    public void Estimates_cover_the_serialized_bytes_and_json_values_of_every_writer()
    {
        string worst = new string('\u0001', 8192) + "\"+<&\ud800x\udc00\ud83d\ude80\uffff";
        var tags = new[] { worst, "", worst };
        short[] heights = Enumerable.Repeat(short.MinValue, TileRegion.TileCount).ToArray();
        ushort[] materials = Enumerable.Repeat(ushort.MaxValue, TileRegion.TileCount).ToArray();
        byte[] settings = Enumerable.Repeat(byte.MaxValue, TileRegion.TileCount).ToArray();
        var region = new TileRegion(default, 1);
        region.Planes[0].Heights = new TileLayer<short>(heights);
        region.Planes[0].Underlay = new TileLayer<ushort>(materials);
        region.Planes[0].Overlay = new TileLayer<ushort>(materials);
        region.Planes[0].OverlayShape = new TileLayer<byte>(settings);
        region.Planes[0].OverlayRotation = new TileLayer<byte>(settings);
        region.Planes[0].Settings = new TileLayer<byte>(settings);
        region.Objects.Add(new TileObject { Id = long.MinValue, ArchetypeId = worst, Tags = [.. tags] });
        region.Markers.Add(new TileMarker { Name = worst, Tags = [.. tags] });
        var manifest = new TileWorldManifest
        {
            Id = worst, Schema = worst, DisplayName = worst, TileSize = float.Epsilon, PlaneHeight = float.MinValue,
            NextObjectId = long.MaxValue, CatalogPaths = [.. tags],
            Regions = [new() { Rx = int.MinValue, Rz = int.MaxValue, Hash = worst }],
            Markers = [new() { Name = worst, X = int.MinValue, Tags = [.. tags] }],
            FoliageLayers = [new()
            {
                Id = worst, OriginX = float.MaxValue, OriginZ = float.MinValue, Spacing = float.Epsilon, Density = settings,
                Archetypes = [new() { Id = worst, Weight = float.MaxValue }], AllowedUnderlays = [.. materials],
            }],
            Clearance = new()
            {
                MeshRoot = worst, WaiverTag = worst, CellSize = float.Epsilon,
                Rules = [new() { Name = worst, SubjectTags = [.. tags], ObstacleTags = [.. tags], Tolerance = float.MaxValue }],
            },
        };
        var prefab = new TilePrefab
        {
            Name = worst, Width = 64, Height = 64, PlaneCount = 1,
            Planes = [new()
            {
                HeightsRelative = Enumerable.Repeat(short.MinValue, 65 * 65).ToArray(), Underlay = materials, Overlay = materials,
                OverlayShape = settings, OverlayRotation = settings, Settings = settings,
            }],
            Objects = [new() { ArchetypeId = worst, SizeX = int.MinValue, SizeZ = int.MaxValue, Tags = [.. tags] }],
            Markers = [new() { Name = worst, Tags = [.. tags] }],
        };
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string prefabPath = Path.Combine(fixture.Directory, "prefab.json");
        TilePrefabFile.Save(prefab, prefabPath);

        (TileWriteBudget Estimate, byte[] Encoded)[] cases =
        [
            (TileWriteBudget.Region(region), TileRegionFile.PreviewCanonical(region)),
            (TileWriteBudget.Manifest(manifest), JsonSerializer.SerializeToUtf8Bytes(manifest, TileWorldJson.Manifest)),
            (TileWriteBudget.Prefab(prefab), File.ReadAllBytes(prefabPath)),
        ];
        foreach (var (estimate, encoded) in cases)
        {
            using var parsed = JsonDocument.Parse(encoded);
            Assert.InRange(encoded.LongLength, 1, estimate.Bytes);
            Assert.InRange(CountValues(parsed.RootElement), 1, estimate.Tokens);
        }
    }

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

    private static long CountValues(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => 1 + value.EnumerateArray().Sum(CountValues),
        JsonValueKind.Object => 1 + value.EnumerateObject().Sum(member => 1 + CountValues(member.Value)),
        _ => 1,
    };
}
