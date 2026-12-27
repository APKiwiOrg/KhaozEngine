using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Water;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Storage;

public sealed class MapPatchDigestReuseTests
{
    [Fact]
    public void A_changed_or_equal_new_patch_object_is_hashed_for_itself()
    {
        var digests = new MapPatchDigests();
        MapSurfacePatch patch = SurfacePatchFixtures.Sample();
        string first = digests.Of(patch);
        var work = new MapPatchDigestWork();
        using (work.ObserveForTests())
        {
            Assert.Equal(first, digests.Of(patch));
            Assert.Equal(0, work.Digests);
            Assert.Equal(first, digests.Of(patch.Clone()));
            Assert.Equal(1, work.Digests);
        }
        MapSurfacePatch changed = patch.Clone();
        changed.Heights[0]++;
        Assert.Equal(MapSurfaceSemantics.PatchDigest(changed), digests.Of(changed));
        Assert.NotEqual(first, digests.Of(changed));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_foreign_session_that_hands_out_changed_bytes_under_the_old_digest_is_refused(bool effective, bool composed)
    {
        R2AcquisitionProbeSource probe = AcquisitionConformanceFixtures.OneSeed();
        probe.FindFault = found => { found.Patches[0].Patch!.Heights[0]++; return found; };
        MapDocumentException error = Assert.Throws<MapDocumentException>(() => Run(probe, effective, composed));
        AssertRefused(probe, error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_foreign_wrapper_of_an_engine_session_is_hashed_again(bool effective)
    {
        R2AcquisitionProbeSource probe = AcquisitionConformanceFixtures.OneSeed();
        var document = MapDocumentSurfaceSource.Capture(Document(probe));
        using IMapSurfaceAcquisitionSession engine = document.OpenAcquisition(AcquisitionConformanceFixtures.Scope());
        probe.FindFault = _ =>
        {
            MapPatchFindResult found = engine.FindPatches();
            found.Patches[0].Patch!.Heights[0]++;
            return found with { SnapshotId = probe.SnapshotId };
        };
        probe.DiscoveryKeys = Array.Empty<MapPatchKey>();
        probe.ReservationsFault = _ => engine.ReservedPatchKeys;
        MapDocumentException error = Assert.Throws<MapDocumentException>(() => Run(probe, effective, composed: false));
        Assert.Equal(MapDocumentRefusal.DigestMismatch, error.Reason);
        Assert.Equal(AcquisitionConformanceFixtures.Seed, error.Patch);
    }

    [Fact]
    public void A_foreign_source_cannot_change_a_patch_after_handing_it_out()
    {
        R2AcquisitionProbeSource probe = AcquisitionConformanceFixtures.OneSeed();
        string digest = probe.Reads[AcquisitionConformanceFixtures.Seed].SemanticSha256!;
        MapScopedSurfaces view = MapScopedSurfaces.Acquire(probe, AcquisitionConformanceFixtures.Scope(), Array.Empty<string>());
        probe.Session.ReturnedPatches[0].Heights[0]++;
        MapPatchRead held = view.Patch(AcquisitionConformanceFixtures.Seed);
        Assert.Equal(digest, held.SemanticSha256);
        Assert.Equal(digest, MapSurfaceSemantics.PatchDigest(held.Patch!));
    }

    [Fact]
    public void A_copy_an_engine_source_handed_out_can_change_without_touching_its_digest()
    {
        var source = MapDocumentSurfaceSource.Capture(Document(AcquisitionConformanceFixtures.OneSeed()));
        MapPatchRead first = source.ReadPatch(AcquisitionConformanceFixtures.Seed);
        first.Patch!.Heights[0]++;
        MapPatchRead second = source.ReadPatch(AcquisitionConformanceFixtures.Seed);
        Assert.Equal(first.SemanticSha256, second.SemanticSha256);
        Assert.Equal(second.SemanticSha256, MapSurfaceSemantics.PatchDigest(second.Patch!));
        Assert.NotEqual(second.SemanticSha256, MapSurfaceSemantics.PatchDigest(first.Patch));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_acquisition_from_an_engine_source_hashes_a_patch_only_where_it_reads_its_bytes(bool tiled)
    {
        MapDocument document = Document(AcquisitionConformanceFixtures.OneSeed());
        string? directory = tiled ? SurfaceStorageFixtures.SaveToTemp(document) : null;
        try
        {
            IMapSurfaceSource source = tiled ? MapStoredSurfaceSource.Open(directory!) : MapDocumentSurfaceSource.Capture(document);
            var work = new MapPatchDigestWork();
            using (work.ObserveForTests())
            {
                MapScopedSurfaces view = MapScopedSurfaces.Acquire(source, AcquisitionConformanceFixtures.Scope(), Array.Empty<string>());
                Assert.Equal(MapAcquireStatus.Complete, view.Status);
                Assert.Single(view.Witness.Present);
            }
            Assert.Equal(tiled ? 1 : 0, work.Digests);
        }
        finally { if (directory is not null) Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_witness_digests_match_native_and_prefab_patch_payloads(bool captureFoliageWindow)
    {
        var prefab = PrefabFixtures.Create();
        using var fixture = new NativeSceneFixture(prefab.Document, prefab.Assets);
        var source = NativeSceneFixtures.Open(fixture, false);
        var scope = MapSceneScopeTests.Window(-64, 64);
        var result = captureFoliageWindow
            ? MapSceneAcquisition.Run(source, scope, new(source.Data.Limits),
                new MapFoliageWindowRequest([], new HashSet<MapSceneResourceKey>(), []))
            : source.Acquire(scope);
        Assert.True(result.Witness.CompleteForScope);
        var view = result.Scene!.SurfaceView;

        Assert.Contains(view.Witness.Present, entry => entry.Key.SurfaceId == "exterior");
        Assert.Contains(view.Witness.Present, entry => entry.Key.SurfaceId == "a/floor");
        foreach (var (key, digest) in view.Witness.Present)
        {
            MapSurfacePatch patch = Assert.IsType<MapSurfacePatch>(view.Patch(key).Patch);
            Assert.Equal(MapSurfaceSemantics.PatchDigest(patch), digest);
        }
    }

    [Fact]
    public void A_water_window_hashes_each_patch_once_and_not_once_per_cell()
    {
        using var fixture = MapWaterDependencyReuseTests.FullSquare();
        var scene = NativeSceneFixtures.Open(fixture, false).Acquire(NativeSceneFixtures.WaterWindow()).Scene!;
        var work = new MapPatchDigestWork();
        using (work.ObserveForTests())
        {
            using MapScopedWaterResult water = MapWaterScopedCompiler.Compile(scene, .25f, null, false);
            Assert.Equal(64, water.Cells.Count);
        }
        Assert.InRange(work.Digests, 0, scene.SurfaceView.Witness.Present.Count);
    }

    static void Run(R2AcquisitionProbeSource probe, bool effective, bool composed)
    {
        MapEffectiveContext context = AcquisitionConformanceFixtures.Context(probe);
        IMapSurfaceAcquisitionSource source = composed ? new MapComposedSurfaceSource(context, probe) : probe;
        if (effective) MapEffectiveAcquisition.Run(source, AcquisitionConformanceFixtures.Scope(), null, context);
        else MapScopedAcquisition.Run(source, AcquisitionConformanceFixtures.Scope(), null);
    }

    static void AssertRefused(R2AcquisitionProbeSource probe, MapDocumentException error)
    {
        Assert.Equal(MapDocumentRefusal.DigestMismatch, error.Reason);
        Assert.Equal(AcquisitionConformanceFixtures.Seed, error.Patch);
        Assert.Equal(probe.Reads[AcquisitionConformanceFixtures.Seed].SemanticSha256, error.ExpectedHash);
        Assert.Equal(MapSurfaceSemantics.PatchDigest(probe.Session.ReturnedPatches[0]), error.ActualHash);
    }

    static MapDocument Document(R2AcquisitionProbeSource probe)
    {
        MapDocument document = AcquisitionBoundFixtures.Document();
        document.Surfaces.Refs.AddRange(probe.Metadata);
        foreach (MapPatchRead read in probe.Reads.Values) AcquisitionBoundFixtures.Add(document, read.Patch!);
        return document;
    }
}
