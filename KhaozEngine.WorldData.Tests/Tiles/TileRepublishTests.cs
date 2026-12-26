using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;
using static KhaozEngine.Tests.WorldData.TileLayerTests;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

/// <summary>What a publication after the first one sends, and that nobody can tell it from a copy of everything. Runs alone, because the native counts cover the whole process.</summary>
[Collection("AllocSensitive")]
public sealed class TileRepublishTests
{
    private static readonly RegionCoord A = new(0, 0), B = new(1, 0), C = new(0, 1), D = new(-1, 0), E = new(2, 0);
    private static readonly TileReadScope OnlyA = new([A], TileRegionRows.AllLayers, Objects: true, Markers: true);

    /// <summary>A world that streams from a folder, with its native copy. Region E is on disk only.</summary>
    private sealed class Subject : IDisposable
    {
        private readonly TileFormatParityTests.ManifestFile _files = new([]);

        internal Subject(bool copiesEverything = false)
        {
            var seed = new TileWorldDocument { Id = "republish", PlaneCount = 2 };
            foreach (var key in (RegionCoord[])[A, B, C, D, E])
            {
                var region = seed.GetOrCreateRegion(key);
                foreach (var plane in region.Planes)
                {
                    // Ground in the first rows only, with one of water, because the comparison of a mesh takes most of the time.
                    const int ground = 10 * TileRegion.Size, pool = 8;
                    for (int i = 0; i < TileRegion.TileCount; i++) plane.HeightsOrAlloc()[i] = (short)(10 * key.Rx + i % 7);
                    for (int i = 0; i < ground; i++)
                    {
                        plane.UnderlayOrAlloc()[i] = i / TileRegion.Size == pool ? (ushort)4 : (ushort)9;
                        if (i % 9 == 0) plane.OverlayOrAlloc()[i] = 9;
                    }
                    plane.OverlayShapeOrAlloc()[9] = (byte)TileOverlayShape.CornerQuarter;
                    plane.OverlayRotationOrAlloc()[9] = 1;
                    plane.SettingsOrAlloc()[11] = (byte)TileSettings.Blocked;
                }
                seed.AddObject("oak", key.OriginX + 3, key.OriginZ + 4, 0, 1, ["tree"]);
                seed.SetMarker($"mark {key}", key.OriginX + 5, key.OriginZ + 5, 0, ["north"]);
            }
            seed.SetClearance(new("meshes", rules: [new("trees", ["tree"], ["wall"])]));
            seed.SetFoliageLayer(new("grass", 0, 0, 0, 1, 16, 16, new byte[256], 1, 1, 1, 1, 0, [new("oak", 1)]));
            TileWorldFile.Save(seed, _files.Directory);
            Source = TileWorldSource.Open(_files.Directory);
            foreach (var key in (RegionCoord[])[A, B, C, D]) Source.EnsureLoaded(key);
            Mirror = Document.StartNativeMirror();
            Mirror.Gates.CopiesEverything = copiesEverything;
        }

        internal TileWorldSource Source { get; }
        internal TileWorldDocument Document => Source.Document;
        internal TileNativeMirror Mirror { get; }
        internal TileWorldCatalogs FirstCatalogs { get; } = TileProductFixture.Catalogs();
        internal TileWorldCatalogs OtherCatalogs { get; } = TileProductFixture.Catalogs();
        internal TileWorldCatalogs Catalogs => UsesOther ? OtherCatalogs : FirstCatalogs;
        internal bool UsesOther { get; set; }

        internal TileRegion Region(RegionCoord key) => Document.GetRegion(key)!;
        internal TilePlaneData Ground(RegionCoord key) => Region(key).Planes[0];
        internal IDictionary<RegionCoord, TileRegion> Residents => (IDictionary<RegionCoord, TileRegion>)Document.Regions;
        internal void Save() => TileWorldFile.Save(Document, _files.Directory);
        internal TileNativeRead Read() => TileProductFixture.Read(Document, Catalogs);

        /// <summary>Opens the next full read and says what its patch held, or null when there was none.</summary>
        internal TileNativeRead Read(out TilePatchBytes? patch)
        {
            TilePatchBytes? seen = null;
            Mirror.Gates.WatchNextPatch(sent => seen = TilePatchBytes.Of(sent));
            var read = Read();
            patch = seen;
            return read;
        }

        internal void FailToRead<T>() where T : Exception => Assert.Throws<T>(() => Read().Dispose());

        public void Dispose()
        {
            Mirror.Dispose();
            _files.Dispose();
        }
    }

    /// <summary>One change of a world, and the regions that the patch of the next full read brings. Null stands for no patch at all.</summary>
    private sealed record Step(string Name, Action<Subject> Change, RegionCoord[]? Sent);

    private static Step[] Steps() =>
        [
            new("the first read", _ => { }, [A, B, C, D]),
            new("nothing", _ => { }, null),
            new("a height", s => s.Document.SetCornerHeightCm(3, 4, 0, 77), [A]),
            new("an underlay", s => s.Document.SetUnderlay(B.OriginX + 3, 4, 0, 4), [B]),
            new("an overlay on the upper plane", s => s.Document.SetOverlay(3, C.OriginZ + 4, 1, 4), [C]),
            new("a shape", s => s.Document.SetOverlayShape(D.OriginX + 9, 0, 0, TileOverlayShape.DiagonalHalf), [D]),
            new("a rotation", s => s.Document.SetOverlayRotation(9, 0, 0, 3), [A]),
            new("a setting", s => s.Document.SetSettings(12, 0, 0, TileSettings.Blocked), [A]),
            new("an object that comes", s => s.Document.AddObject("oak", B.OriginX + 9, 9, 0, 2, ["new"]), [B]),
            new("an object that crosses a border",
                s => s.Document.MoveObject(s.Region(B).Objects[^1].Id, 12, C.OriginZ + 12, 0), [B, C]),
            new("an object that goes", s => s.Document.RemoveObject(s.Region(C).Objects[^1].Id), [C]),
            new("a marker", s => s.Document.SetMarker("dock", D.OriginX + 1, 1, 0, ["east"]), [D]),
            new("a tag of an object, edited in place", s => s.Region(A).Objects[0].Tags![0] = "wall", [A]),
            new("a tag of a marker, edited in place", s => s.Region(A).Markers[0].Tags!.Add("late"), [A]),
            new("a direct write", s => s.Ground(B).Heights![70] = -33, [B]),
            new("an equal layer in place of another", s => s.Ground(B).Heights = new(s.Ground(B).Heights!.ToArray()), null),
            new("an edit beside that layer", s => s.Document.SetCornerHeightCm(4, 4, 0, 78), [A]),
            new("a load", s => Assert.NotNull(s.Source.EnsureLoaded(E)), [E]),
            new("a save", s => s.Save(), null),
            new("an unload", s => Assert.True(s.Source.Unload(D)), []),
            new("a delete", s => Assert.True(s.Document.DeleteRegion(C)), []),
            new("a region that goes and comes back", s =>
            {
                var region = s.Region(B);
                Assert.True(s.Document.DetachRegion(B));
                s.Document.RestoreRegion(region);
            }, [B]),
            new("another object with the same region", s =>
                s.Residents[B] = TileRegionRows.Decode(TileFormatCorpus.Body(s.Region(B))).Region, null),
            new("an edit beside that region", s => s.Document.SetCornerHeightCm(5, 4, 0, 79), [A, B]),
            new("a new region", s => s.Document.GetOrCreateRegion(new(4, 4)), [new(4, 4)]),
            new("another order", s =>
            {
                var turned = s.Residents.Take(2).Reverse().Concat(s.Residents.Skip(2)).ToArray();
                s.Residents.Clear();
                foreach (var (key, region) in turned) s.Residents.Add(key, region);
            }, [B, A]),
            new("a catalog edit", s => s.FirstCatalogs.Archetypes["oak"].SizeZ = 2, []),
            new("another catalog", s => s.UsesOther = true, []),
            new("the first catalog again", s => s.UsesOther = false, []),
            new("another density", s => s.Document.SetFoliageLayer(s.Document.FoliageLayers[0].WithDensity([.. new byte[255], 9])), []),
            new("a read of one region between two edits", s =>
            {
                s.Document.SetCornerHeightCm(6, 4, 0, 80);
                TileNativeMirror.Read(s.Document, s.Catalogs, OnlyA).Dispose();
                s.Document.SetCornerHeightCm(B.OriginX + 6, 4, 0, 81);
            }, [B, A, new(4, 4), E]),
            new("an edit after the next full read", s => s.Document.SetCornerHeightCm(B.OriginX + 7, 4, 0, 82), [B]),
            new("a capture that fails", s =>
            {
                s.Document.SetCornerHeightCm(7, 4, 0, 83);
                s.Mirror.FailNextCaptureForTests();
                s.FailToRead<InvalidOperationException>();
            }, null),
            new("an adoption that fails, and an edit", s =>
            {
                s.Document.SetCornerHeightCm(8, 4, 0, 84);
                s.Document.TileTracking!.FailNextAdoptionForTests();
                s.FailToRead<ArgumentOutOfRangeException>();
                s.Document.SetCornerHeightCm(B.OriginX + 8, 4, 0, 85);
            }, [B]),
            new("a refusal, and a retry", s =>
            {
                s.Document.SetCornerHeightCm(9, 4, 0, 86);
                s.Document.UnloadedRegionHashes.Add(B, "conflict");
                s.FailToRead<TileAdmissionException>();
                s.Document.UnloadedRegionHashes.Remove(B);
            }, [B, A]),
            new("a refusal, and an undo", s =>
            {
                int at = TilePlaneData.Index(10, 4);
                short before = s.Ground(A).Heights![at];
                s.Ground(A).Heights![at] = 87;
                s.Document.UnloadedRegionHashes.Add(E, "conflict");
                s.FailToRead<TileAdmissionException>();
                s.Document.UnloadedRegionHashes.Remove(E);
                s.Ground(A).Heights![at] = before;
            }, [A, E]),
        ];

    /// <summary>Thirty regions with four planes, and one corner inside the first of them.</summary>
    [NativeFact]
    public void OneEditSendsOneRegion()
    {
        var world = TileWorkloadWorld.Generate();
        var document = world.Document;
        RegionCoord edited = document.Regions.Keys.First();
        using var mirror = document.StartNativeMirror();
        Assert.Equal((30, 0, 30, 0, 30 * document.PlaneCount), Counts(Next(out var first)));
        Assert.Equal((true, 0L), (first.Catalog > 0, first.Density));

        document.SetCornerHeightCm(edited.OriginX + 5, edited.OriginZ + 5, 0, 1234);
        Assert.Equal((1, 29, 1, 0, document.PlaneCount), Counts(Next(out var one)));
        Assert.Equal([edited], one.Sent);
        var rows = TileRegionRows.Stage(document.GetRegion(edited)!);
        Assert.Equal((rows.Encode(layers: false).Length, TileRegionFile.WriteCanonical(TileRegionRows.Decode(rows.Encode()).Region).Length, first.Header, 0L),
            (one.Rows, one.Canonical, one.Header, one.Catalog));

        // A raster goes along with each patch, because a header without it would drop what the copy covers.
        var density = new byte[1024 * 1024];
        TileFoliageLayer raster = new("raster", 0, 0, 0, 1, 1024, 1024, density, 1, 1, 1, 1, 0, [new("tree-0", 1)]);
        document.SetFoliageLayer(raster);
        Next(out _);
        document.SetCornerHeightCm(edited.OriginX + 5, edited.OriginZ + 5, 0, 1235);
        Assert.Equal((1, 29, 1, 0, document.PlaneCount), Counts(Next(out var beside)));
        Assert.Equal((one.Rows, density.Length), (beside.Rows, beside.Density));

        density[7] = 1;
        document.SetFoliageLayer(raster.WithDensity(density));
        Assert.Equal((0, 30, 0, 0, 0), Counts(Next(out var alone)));
        Assert.Equal((0L, 0L, density.Length, 0L), (alone.Rows, alone.Canonical, alone.Density, alone.Catalog));

        TilePatchBytes Next(out TilePatchBytes patch)
        {
            TilePatchBytes? seen = null;
            mirror.Gates.WatchNextPatch(sent => seen = TilePatchBytes.Of(sent));
            Read(document, world.Catalogs).Dispose();
            Assert.NotNull(seen);
            return patch = seen;
        }

        static (int Sent, int Kept, int Texts, long InlineLayers, int Planes) Counts(TilePatchBytes patch) =>
            (patch.Sent.Length, patch.Kept.Length, patch.CanonicalTexts, patch.InlineLayers, patch.Planes);
    }

    private static string Name(IEnumerable<RegionCoord> regions) => string.Join(' ', regions);

    [NativeFact]
    public void ARepublishedWorldEqualsAFreshOne()
    {
        using var subject = new Subject();
        foreach (var step in Steps())
        {
            step.Change(subject);
            using var read = subject.Read(out var patch);
            Assert.Equal((step.Name, step.Sent is { } sent ? Name(sent) : null), (step.Name, patch is null ? null : Name(patch.Sent)));

            var fresh = Scratch(subject.Document);
            CompareProducts(fresh, subject.Document, subject.Catalogs, subject.Catalogs);
            using var mirror = fresh.StartNativeMirror();
            using var expected = TileProductFixture.Read(fresh, subject.Catalogs);
            AssertSameBlocks(expected, read, subject);
        }
    }

    /// <summary>A document of its own with the same content, down to the layers.</summary>
    private static TileWorldDocument Scratch(TileWorldDocument document)
    {
        var copy = new TileWorldDocument
        {
            Id = document.Id, DisplayName = document.DisplayName, TileSize = document.TileSize, PlaneCount = document.PlaneCount,
            PlaneHeight = document.PlaneHeight, NextObjectId = document.NextObjectId, Source = document.Source,
        };
        copy.CatalogPaths.AddRange(document.CatalogPaths);
        foreach (var region in document.Regions.Values) copy.AttachRegion(TileRegionRows.Decode(TileFormatCorpus.Body(region)).Region);
        foreach (var (key, hash) in document.UnloadedRegionHashes) copy.UnloadedRegionHashes.Add(key, hash);
        foreach (var layer in document.FoliageLayers) copy.SetFoliageLayer(layer);
        copy.SetClearance(document.Clearance);
        return copy;
    }

    /// <summary>What no product shows: the header with its foliage, the bodies, what the copy covers and the identities.</summary>
    private static void AssertSameBlocks(in TileNativeRead expected, in TileNativeRead actual, Subject subject)
    {
        Assert.Equal(TileManifestRows.Stage(expected.CopyManifestForTests(), "").Encode(),
            TileManifestRows.Stage(actual.CopyManifestForTests(), "").Encode());
        foreach (var key in subject.Document.Regions.Keys.Concat([C, D, new(9, 9)]))
            Assert.Equal(expected.Admit(KHAOZ_TILES_MEMBERSHIP, key).membership, actual.Admit(KHAOZ_TILES_MEMBERSHIP, key).membership);
        foreach (var key in subject.Document.Regions.Keys)
        {
            Assert.Equal(expected.Admit(KHAOZ_TILES_REGION, key).canonical_valid, actual.Admit(KHAOZ_TILES_REGION, key).canonical_valid);
            Assert.Equal(TileFormatCorpus.Body(expected.CopyRegion(key)), TileFormatCorpus.Body(actual.CopyRegion(key)));
        }
        foreach (var kind in (khaoz_tiles_identity_kind[])[KHAOZ_TILES_IDENTITY_WORLD, KHAOZ_TILES_IDENTITY_CATALOGS, KHAOZ_TILES_IDENTITY_COMBINED])
            Assert.Equal(expected.ReadIdentity(kind), actual.ReadIdentity(kind));
    }

    /// <summary>What the journal and the document say about one publication.</summary>
    private sealed record Receipt(string Step, ulong Generation, string Acknowledged, string Changes, string Order);

    [NativeFact]
    public void KeptRegionsChangeNoReceipt()
    {
        using Subject keeping = new(), copying = new(copiesEverything: true);
        using var kept = new Witness(keeping);
        using var copied = new Witness(copying);
        int regionsKept = 0;
        // The lists hold regions of one world each, so each world gets steps of its own.
        foreach (var (step, twin) in Steps().Zip(Steps()))
        {
            step.Change(keeping);
            twin.Change(copying);
            Assert.Equal(copied.Next(step.Name, out var everything), kept.Next(step.Name, out var changes));
            regionsKept += changes?.Kept.Length ?? 0;
            if (everything is null) continue;
            Assert.Equal(Name(copying.Document.Regions.Keys), Name(everything.Sent));
            Assert.Empty(everything.Kept);
        }
        Assert.NotEqual(0, regionsKept);
    }

    /// <summary>Holds the last publication of a world, so that the next one can be compared with it.</summary>
    private sealed class Witness(Subject subject) : IDisposable
    {
        private TileRendererLease? _last;

        internal Receipt Next(string step, out TilePatchBytes? patch)
        {
            using var read = subject.Read(out patch);
            Assert.True(subject.Mirror.TryAcquireRendererLease(subject.Catalogs, out var next, out _));
            var changes = _last is null || _last.Generation == next.Generation ? [] : TileBridgeTests.Changes(_last.Token, next.Token).Select(change =>
                (change.key.area, change.key.kind, change.key.x, change.key.z, Change: change.kind, change.cause, change.generation));
            var receipt = new Receipt(step, read.Generation, string.Join(' ', read.AcknowledgedForTests),
                string.Join(' ', changes), Order(read));
            _last?.Dispose();
            _last = next;
            return receipt;
        }

        /// <summary>A bake lists its regions in the stored order of the residents.</summary>
        private static string Order(in TileNativeRead read)
        {
            using var baked = new TileBakeParityTests.Baked(TileBakeParityTests.Bake(read, out _));
            return Name(baked.Copy().Map.Keys);
        }

        public void Dispose() => _last?.Dispose();
    }

    /// <summary>Writing a region trims its planes, and both the document and the copy to compare with have to keep theirs.</summary>
    [NativeFact]
    public void APublicationLeavesAuthoredZerosWhereTheyAre()
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        var region = document.GetOrCreateRegion(A);
        foreach (var plane in region.Planes)
        {
            plane.HeightsOrAlloc();
            plane.UnderlayOrAlloc();
            plane.OverlayOrAlloc();
            plane.OverlayShapeOrAlloc();
            plane.OverlayRotationOrAlloc();
            plane.SettingsOrAlloc();
        }
        object?[] Layers() => [.. region.Planes.SelectMany(plane => (object?[])
            [plane.Heights, plane.Underlay, plane.Overlay, plane.OverlayShape, plane.OverlayRotation, plane.Settings])];
        object?[] before = Layers();
        region.Dirty = false;
        using var mirror = document.StartNativeMirror();
        using var read = Read(document, null);
        Assert.All(before.Zip(Layers()), pair => Assert.Same(pair.First, pair.Second));
        Assert.False(region.Dirty);
        Assert.Equal(TileFormatCorpus.Body(region), TileFormatCorpus.Body(read.CopyRegion(A)));
        Assert.Equal(TileWorldHash.OfWorld(Scratch(document)), read.ReadIdentity(KHAOZ_TILES_IDENTITY_WORLD));
        using var again = Read(document, null);
        Assert.True(read.SharesPublicationForTests(again));
    }

    [NativeFact]
    public void AReadThatFindsNothingChangedOpensNoWriterAndSharesNothing()
    {
        using var subject = new Subject();
        subject.Read().Dispose();
        var heights = subject.Ground(A).Heights = new(subject.Ground(A).Heights!.ToArray());
        var writer = subject.Mirror.Gates.ObserveNextWriter();
        subject.Read().Dispose();
        Assert.False(writer.IsCompleted);
        Assert.False(MovesWhenWritten(heights));
    }

    [NativeFact]
    public void ALayerOutsideTheScopeIsNotShared()
    {
        var document = Complete();
        TilePlaneData ground = document.GetRegion(A)!.Planes[0], beside = document.GetRegion(D)!.Planes[0];
        var image = TileLiveImage.Capture(document, null, new([A], Layers: 1, Plane: 0));
        Assert.Equal((true, false, false),
            (MovesWhenWritten(ground.Heights!), MovesWhenWritten(ground.Underlay!), MovesWhenWritten(beside.Heights!)));
        GC.KeepAlive(image);
    }

    /// <summary>A write into a buffer that was handed out goes into a new one. That is how a mark shows.</summary>
    private static bool MovesWhenWritten<T>(TileLayer<T> layer) where T : unmanaged, IEquatable<T>
    {
        using var before = layer.Read();
        layer[0] = layer[1];
        using var after = layer.Read();
        return !before.SameBuffer(after);
    }

    [NativeTheory]
    [InlineData("refused before the commit")]
    [InlineData("a world that cannot be copied")]
    [InlineData("committed and not adopted")]
    [InlineData("committed and refused by the journal")]
    [InlineData("adopted by a retry")]
    [InlineData("disposed while it was pending")]
    public void AFailureLeavesNoHolderAndTakesNoMarkOff(string ending)
    {
        var start = Settle();
        FailAndWrite(ending);
        Assert.Equal(start, Settle());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailAndWrite(string ending)
    {
        using var subject = new Subject();
        subject.Read().Dispose();
        var heights = subject.Ground(A).Heights!;
        heights[0] = 500;
        // A world that cannot be copied is refused before anything of it is shared.
        bool committed = false, shared = true;
        switch (ending)
        {
            case "refused before the commit":
                subject.Document.UnloadedRegionHashes.Add(A, "conflict");
                subject.FailToRead<TileAdmissionException>();
                subject.Document.UnloadedRegionHashes.Remove(A);
                break;
            case "a world that cannot be copied":
                var plane = subject.Ground(B);
                subject.Region(B).Planes[0] = null!;
                using (var none = subject.Read()) Assert.Equal(TileLiveIssue.NullPlane, none.Reason);
                subject.Region(B).Planes[0] = plane;
                shared = false;
                break;
            case "committed and refused by the journal":
                subject.Document.TileTracking!.FailNextAdoptionForTests();
                subject.FailToRead<ArgumentOutOfRangeException>();
                committed = true;
                break;
            default:
                subject.Mirror.FailNextCaptureForTests();
                subject.FailToRead<InvalidOperationException>();
                committed = true;
                break;
        }
        Assert.Equal(committed, subject.Mirror.PendingForTests.generation != 0);
        if (ending == "adopted by a retry")
        {
            using var adopted = subject.Read();
            Assert.True(MovesWhenWritten(heights));
            Assert.Equal(500, adopted.CopyRegion(A).Planes[0].Heights![0]);
            return;
        }
        Assert.Equal(shared, MovesWhenWritten(heights));
        if (ending == "disposed while it was pending") return;

        // Native code can already read what is committed, whether the document has adopted it or not.
        using var current = TilePatchTests.Lease(subject.Mirror.WriterForTests, out var lease);
        Assert.Equal(committed ? 500 : 0, TilePatchTests.ReadRows(lease.lease, A).Region.Planes[0].Heights![0]);
    }

    [NativeFact]
    public void AVersionKeepsItsValuesWhileTheDocumentWritesAndAfterItIsGone()
    {
        var start = Settle();
        using (var lease = PublishAndWrite())
        {
            Settle();
            Assert.Equal((0, 9), FirstTile(lease));
        }
        Assert.Equal(start, Settle());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (short Height, ushort Underlay) FirstTile(TileRendererLease lease)
    {
        var plane = TilePatchTests.ReadRows(lease.Token, A).Region.Planes[0];
        return (plane.Heights![7], plane.Underlay![7]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TileRendererLease PublishAndWrite()
    {
        using var subject = new Subject();
        Assert.True(subject.Mirror.TryAcquireRendererLease(subject.Catalogs, out var lease, out _));
        subject.Ground(A).Heights![7] = 900;
        subject.Document.SetUnderlay(7, 0, 0, 4);
        subject.Read().Dispose();
        return lease!;
    }
}
