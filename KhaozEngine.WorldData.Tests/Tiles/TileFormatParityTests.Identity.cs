using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileFormatParityTests
{
    public static IEnumerable<object[]> IdentitySteps() => TileOracleRunner.FormatCases(TileOracleRunner.FixtureRoot)
        .Where(command => command.Opcode == TileOpcode.Identity).Select(command => new object[] { command.Step });

    [NativeTheory]
    [MemberData(nameof(IdentitySteps))]
    public void IdentitiesMatchFrozenSchemeTwoRows(uint step)
    {
        var command = Case(step);
        TileOracleTests.CheckFixture(command);
        ReplayIdentity(command);
    }

    internal static TileRowFrame ReplayIdentity(TileCommand command)
    {
        uint step = command.Step;
        if (step == 8001)
        {
            string raw = TileOracleRunner.Hash(command.Payload);
            using var files = new ManifestFile(Encoding.UTF8.GetBytes(
                $$"""{"formatVersion":1,"id":"w","planeCount":1,"regions":[{"rx":0,"rz":0,"hash":"{{raw.ToUpperInvariant()}}"}]}"""));
            Directory.CreateDirectory(Path.Combine(files.Directory, TileWorldFile.RegionsDirectoryName));
            File.WriteAllBytes(TileWorldFile.RegionPath(files.Directory, default), command.Payload);
            using var reader = TileOriginalReader.Read(files.Directory, null);
            string unloaded = reader.Identity(KHAOZ_TILES_IDENTITY_WORLD);
            var region = Assert.IsType<TileRegion>(reader.EnsureLoaded(default));
            string canonical = TileWorldHash.OfRegion(region);
            Assert.NotEqual(raw, canonical);
            Assert.Equal(raw, reader.VerifiedHash(default));
            region.Objects.Add(new() { Id = 9 });
            TileOriginalCatalogReader.Load(reader, []);
            Assert.Empty(reader.CopyRegion(default).Region.Objects);
            Assert.Same(region, reader.EnsureLoaded(default));
            Assert.NotEqual(unloaded, reader.Identity(KHAOZ_TILES_IDENTITY_WORLD));
            return CompareIdentities(command, reader.Identity, canonical, null);
        }

        var doc = new TileWorldDocument { PlaneCount = 1 };
        using var lifetime = TileVersionReads.Open(doc);
        var store = TileNativeWorld.Of(doc);
        doc.UnloadedRegionHashes[new(-1, 0)] = "AbC";
        var key = new RegionCoord(3, -1);
        doc.UnloadedRegionHashes[key] = step == 8007 ? null! : "AÉ𐐀-not-hex";
        if (step == 8007)
        {
            var version = store.Ask();
            var failure = Assert.Throws<TileWorldException>(() => Identity(version, KHAOZ_TILES_IDENTITY_WORLD));
            Assert.Equal(key, failure.Region);
            return TileOracleTests.AssertRows(command, [new(6, TileFieldType.U32, (uint)failure.Reason!.Value),
                new(7, TileFieldType.I32, (uint)key.Rx), new(8, TileFieldType.I32, unchecked((uint)key.Rz))]);
        }

        var catalog = TileWorldCatalogs.LoadJson("""
            {"archetypes":[{"id":"A","name":"A","meshRef":"m"},{"id":"B","name":"B","meshRef":"m"},
                           {"id":"C","name":"C","meshRef":"m"}]}
            """, "identity");
        catalog.Archetypes["A"].Id = "\ue000";
        catalog.Archetypes["B"].Id = catalog.Archetypes["C"].Id = "𐀀";
        catalog.Archetypes["C"].LodMeshRef = "";
        catalog.Archetypes["B"].YawOffsetDegrees = command.Float(0);
        var image = store.Ask(catalog);
        Assert.Equal(TileWorldHash.OfWorldAndCatalogs(doc, catalog), Identity(image, KHAOZ_TILES_IDENTITY_COMBINED));
        string lower = doc.UnloadedRegionHashes[key].ToLowerInvariant();
        doc.UnloadedRegionHashes[key] = "changed after capture";
        var yaw = TileNativeWorldReadback.Catalog(image).Archetypes[1].Value.YawOffsetDegrees;
        return CompareIdentities(command, kind => Identity(image, kind), lower, BitConverter.SingleToUInt32Bits(yaw));
    }

    private static TileRowFrame CompareIdentities(TileCommand input, Func<khaoz_tiles_identity_kind, string> read,
        string lower, uint? yaw)
    {
        return TileOracleTests.AssertRows(input, [
            new(1, TileFieldType.F32, yaw.GetValueOrDefault(), Present: yaw.HasValue),
            TileRow.String(2, TileFieldType.Utf8, lower),
            new(3, TileFieldType.Sha256, Bytes: Convert.FromHexString(read(KHAOZ_TILES_IDENTITY_WORLD))),
            new(4, TileFieldType.Sha256, Bytes: Convert.FromHexString(read(KHAOZ_TILES_IDENTITY_CATALOGS))),
            new(5, TileFieldType.Sha256, Bytes: Convert.FromHexString(read(KHAOZ_TILES_IDENTITY_COMBINED))),
        ]);
    }

    [NativeFact]
    public void WorldIdentityTracksResidencyAndFoliage()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        using var lifetime = TileVersionReads.Open(doc);
        var store = TileNativeWorld.Of(doc);
        var key = new RegionCoord(1, 2);
        var region = doc.GetOrCreateRegion(key);
        region.Planes[0].Heights = new(TileRegion.TileCount);
        region.Planes[0].Heights![0] = 13;
        region.Objects.Add(new() { Id = 1, Rotation = 5, X = -1 });
        string World() => Identity(store.Ask(), KHAOZ_TILES_IDENTITY_WORLD);
        string Full()
        {
            Assert.Equal(TileWorldHash.OfWorld(doc), World());
            return World();
        }
        var original = Full();
        region.Planes[0].Heights![0] = 42;
        var edited = Full();
        Assert.NotEqual(original, edited);
        doc.SetClearance(new("root"));
        Assert.Equal(edited, Full());
        doc.SetFoliageLayer(new("𐀀", 0, -0f, 2, 1, 1, 1, [12], 4, 1, 1, 2, 0, [new("oak", 2)], [3, 2]));
        var foliage = Full();
        Assert.NotEqual(edited, foliage);
        Assert.True(doc.RemoveRegion(key));
        doc.UnloadedRegionHashes[key] = "ABC";
        Assert.Equal(TileWorldHash.OfWorld(doc), World());
        Assert.NotEqual(foliage, World());
        doc.RestoreRegion(region);
        Assert.Equal(foliage, World());
    }

    [NativeFact]
    public void CatalogIdentityKeepsEditedMaterialTiesOptionalSectionsAndLiteralText()
    {
        var catalog = TileWorldCatalogs.LoadJson("""
            {"materials":[{"id":9,"name":"one","color":"#123456"},{"id":2,"name":"two","color":"#ffffff"}],
             "archetypes":[{"id":"oak","name":"tree","meshRef":"m"}]}
            """, "effective");
        var first = catalog.Materials[9];
        first.Id = 2;
        first.Texture = "";
        first.HeightTexture = "h";
        first.HeightBlendSharpness = 5;
        first.Feather = new();
        first.Steep = new() { Material = 2, ToDegrees = -0f };
        var tree = catalog.Archetypes["oak"];
        tree.Tags = ["z", null!, "\ud800", "a"];
        tree.WalkSurfaces = [null!, new() { Height = 0.5f, MinX = -0f }];
        tree.CollisionHeight = float.NegativeInfinity;
        tree.CollisionBoxes = [new() { YawDegrees = 1.2e-7f }, null!];
        var doc = new TileWorldDocument();
        using var lifetime = TileVersionReads.Open(doc);
        doc.UnloadedRegionHashes[new(-2, 0)] = "\ud800A";
        var version = TileNativeWorld.Of(doc).Ask(catalog);
        Assert.Equal(TileWorldHash.OfWorldAndCatalogs(doc, catalog), Identity(version, KHAOZ_TILES_IDENTITY_COMBINED));
    }

    private static string Identity(TileVersion version, khaoz_tiles_identity_kind kind)
    {
        using var hold = version.Hold();
        return hold.ReadIdentity(kind);
    }

    [NativeFact]
    public void WorldIdentityKeepsRoundTripHeaderAndFoliageNumbers()
    {
        const float odd = 1.2345679f;
        const string signedZero = "1e11ddf36e36bdabacb709ce2577cb377eb1bee80e7f76e1c2063947d509d544";
        const string terrain = "da0d54fa8cb7aea180d0de51ecd2988e7927cd279519297a4574d6793fe857fa";
        const string foliage = "51d4d7a8c0a9db31b6422b0e85d3e457944ea4ae448bbb02b4afbd652a436c81";
        var doc = new TileWorldDocument { PlaneCount = 1, TileSize = -0f, PlaneHeight = float.Epsilon };
        using var lifetime = TileVersionReads.Open(doc);
        doc.UnloadedRegionHashes[new(-2, 3)] = "ABC";
        var store = TileNativeWorld.Of(doc);
        Assert.Equal(signedZero, TileWorldHash.OfWorld(doc));
        Assert.Equal(signedZero, Identity(store.Ask(), KHAOZ_TILES_IDENTITY_WORLD));

        doc.TileSize = odd;
        Assert.Equal(terrain, TileWorldHash.OfWorld(doc));
        Assert.Equal(terrain, Identity(store.Ask(), KHAOZ_TILES_IDENTITY_WORLD));

        doc.SetFoliageLayer(new("leaf", 0, -0f, float.Epsilon, odd, 1, 1, [5], -7, odd, float.Epsilon, 1, -0f,
            [new("oak", float.Epsilon)], [1], doorClearance: -0f, edgeFade: float.Epsilon));
        Assert.Equal(foliage, TileWorldHash.OfWorld(doc));
        Assert.Equal(foliage, Identity(store.Ask(), KHAOZ_TILES_IDENTITY_WORLD));
    }
}
