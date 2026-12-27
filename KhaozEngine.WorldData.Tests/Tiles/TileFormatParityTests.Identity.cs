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
using static KhaozEngine.Native.Interop.KhaozNative;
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

        using var store = new IdentityStore();
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.UnloadedRegionHashes[new(-1, 0)] = "AbC";
        var key = new RegionCoord(3, -1);
        doc.UnloadedRegionHashes[key] = step == 8007 ? null! : "AÉ𐐀-not-hex";
        if (step == 8007)
        {
            store.Publish(doc, null, TileReadScope.Full);
            var failure = Assert.Throws<TileWorldException>(() => store.Read(KHAOZ_TILES_IDENTITY_WORLD));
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
        var image = store.Publish(doc, catalog, TileReadScope.Full);
        Assert.Equal(TileWorldHash.OfWorldAndCatalogs(doc, catalog), store.Read(KHAOZ_TILES_IDENTITY_COMBINED));
        string lower = doc.UnloadedRegionHashes[key].ToLowerInvariant();
        doc.UnloadedRegionHashes[key] = "changed after capture";
        var yaw = TileCatalogRows.Decode(image.Catalog).Archetypes[1].Value.YawOffsetDegrees;
        return CompareIdentities(command, store.Read, lower, BitConverter.SingleToUInt32Bits(yaw));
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
    public void WorldIdentityTracksResidencyAndFoliageAndRefusesCoverageGaps()
    {
        using var store = new IdentityStore();
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var key = new RegionCoord(1, 2);
        var region = doc.GetOrCreateRegion(key);
        region.Planes[0].Heights = new(TileRegion.TileCount);
        region.Planes[0].Heights![0] = 13;
        region.Objects.Add(new() { Id = 1, Rotation = 5, X = -1 });
        string World() => store.Read(KHAOZ_TILES_IDENTITY_WORLD);
        string Full()
        {
            store.Publish(doc, null, TileReadScope.Full);
            Assert.Equal(TileWorldHash.OfWorld(doc), World());
            return World();
        }
        var original = Full();
        store.Publish(doc, null, TileReadScope.Full with { Layers = 1 });
        Assert.Equal(khaoz_tiles_admission_reason.KHAOZ_TILES_UNCOVERED_FIELD,
            Assert.Throws<TileAdmissionException>(() => World()).Reason);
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
        store.Publish(doc, null, TileReadScope.Full, new(key, 1, TileBlockAction.Clear, TileBlockAction.Replace));
        Assert.Equal(TileWorldHash.OfWorld(doc), World());
        Assert.NotEqual(foliage, World());
        doc.RestoreRegion(region);
        store.Publish(doc, null, TileReadScope.Full, new(key, 2, TileBlockAction.Replace, TileBlockAction.Clear));
        Assert.Equal(foliage, World());
    }

    [NativeFact]
    public void CatalogIdentityKeepsEditedMaterialTiesOptionalSectionsAndLiteralText()
    {
        using var store = new IdentityStore();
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
        doc.UnloadedRegionHashes[new(-2, 0)] = "\ud800A";
        store.Publish(doc, catalog, TileReadScope.Full);
        Assert.Equal(TileWorldHash.OfWorldAndCatalogs(doc, catalog), store.Read(KHAOZ_TILES_IDENTITY_COMBINED));
    }

    private sealed unsafe class IdentityStore : IDisposable
    {
        private readonly TileStoreHandle _owner;
        private TileCommit _commit;
        private TileLiveImage? _image;

        internal IdentityStore()
        {
            var desc = new khaoz_worldstore_document_desc
            {
                byte_size = (uint)sizeof(khaoz_worldstore_document_desc), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            };
            ulong token;
            TileNativeRefusal.ThrowIfFailed(khaoz_worldstore_create_document(&desc, &token), default);
            _owner = TileStoreHandle.AdoptDocument(token);
        }

        internal TileLiveImage Publish(TileWorldDocument doc, TileWorldCatalogs? catalog, TileReadScope scope,
            TileJournalEntry? entry = null)
        {
            var image = TileLiveImage.Capture(doc, catalog, scope);
            var batch = entry is { } named
                ? TilePatchTests.Standalone(image, _commit, named) : TilePatchTests.Standalone(image, _commit);
            _commit = _owner.Borrow(token => TilePatchWriter.Apply(token, image, batch, _commit.Info.generation));
            return _image = image;
        }

        internal string Read(khaoz_tiles_identity_kind kind) => _owner.Borrow(token =>
        {
            khaoz_worldstore_lease_info info;
            TileNativeRefusal.ThrowIfFailed(khaoz_worldstore_lease_current(token, &info), default);
            using var lease = TileStoreHandle.AdoptLease(info.lease);
            Assert.Equal(_commit.Info.generation, info.generation);
            return lease.Borrow(held => _image!.ReadIdentity(held, _commit, kind));
        });

        public void Dispose() => _owner.Dispose();
    }
}
