using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Storage;

public sealed class AcquisitionReservationWorkTests
{
    [Fact]
    public void ReservationDeltaAgreesWithDetachedSnapshotsAfterDiscoveryMetadataAndReads()
    {
        var source = MapDocumentSurfaceSource.Capture(SessionConformanceFixtures.OnePatch());
        using var session = source.OpenAcquisition(AcquisitionConformanceFixtures.Scope());
        MapPatchKey seed = new("ground", 0, 0), before = new("ground", -1, 0), after = new("ground", 1, 0);
        session.FindPatches();
        var discovered = session.ReservedPatchKeys;
        Check(null, seed);
        Assert.True(session.TryGetSurface("ground", out _));
        Assert.True(session.TryGetIncidentRecords(seed, out _));
        Check(null, seed);
        Assert.Equal(MapPatchStatus.KnownEmpty, session.ReadPatch(after).Status);
        Check(after, seed, after);
        Assert.False(MapAcquisitionReservations.MatchesDelta(session, 2, before, null));
        Assert.Equal(MapPatchStatus.KnownEmpty, session.ReadPatch(before).Status);
        Check(before, before, seed, after);
        Assert.Equal(MapPatchStatus.Present, session.ReadPatch(seed).Status);
        Check(null, before, seed, after);
        Assert.Equal(seed, Assert.Single(discovered));

        void Check(MapPatchKey? added, params MapPatchKey[] ordered)
        {
            Assert.Equal(ordered, session.ReservedPatchKeys.ToArray());
            Assert.True(MapAcquisitionReservations.MatchesDelta(session, ordered.Length, added, null));
        }
    }

    [Theory]
    [Trait("Issue", "2319")]
    [InlineData(false, 8)]
    [InlineData(false, 16)]
    [InlineData(true, 8)]
    [InlineData(true, 16)]
    [InlineData(true, 0)]
    public void AdmittedAcquisitionCopiesOnlyDiscoveryKeysAndKeepsFullSnapshotAnswer(bool effective, int patches)
    {
        var doc = patches == 0 ? AcquisitionBoundFixtures.BoundaryTouch() : SurfaceStorageFixtures.FlatPatches(patches);
        var native = MapDocumentSurfaceSource.Capture(doc);
        IMapSurfaceAcquisitionSource source = effective
            ? new MapComposedSurfaceSource(new(doc.Surfaces, new Dictionary<string, MapEffectiveTransform>(), native.RootSha256), native)
            : native;
        var scope = patches == 0 ? AcquisitionBoundFixtures.TouchScope : AcquisitionConformanceFixtures.Scope() with
        {
            LocalMin = new Vector2(0, -4),
            LocalMax = new Vector2((patches - 1) * 64 + 4, 4),
        };
        using var discovery = source.OpenAcquisition(scope);
        Assert.Equal(MapFindStatus.Complete, discovery.FindPatches().Status);
        var initial = discovery.ReservedPatchKeys;
        Assert.Equal(patches == 0 ? 1 : patches, initial.Count);

        var (actual, copies) = Run(false);
        var (reference, fullCopies) = Run(true);
        Assert.Equal(MapAcquireStatus.Complete, actual.Status);
        Assert.Equal(reference.Status, actual.Status);
        Assert.Equal(reference.ReadWitness.ScopedDigest, actual.ReadWitness.ScopedDigest);
        Assert.Equal(reference.Witness.Present.ToArray(), actual.Witness.Present.ToArray());
        Assert.Equal(reference.Witness.Records.ToArray(), actual.Witness.Records.ToArray());
        Assert.Equal(reference.Witness.KnownEmpty.ToArray(), actual.Witness.KnownEmpty.ToArray());
        Assert.Equal(reference.PagesRead, actual.PagesRead);
        Assert.Equal(reference.RecordReads, actual.RecordReads);
        Assert.Equal(initial.Count, copies);
        Assert.True(fullCopies > copies);
        if (patches == 0)
            Assert.Contains(actual.Witness.Present, patch => patch.Key == new MapPatchKey("half", 0, 0) && !initial.Contains(patch.Key));

        (MapScopedSurfaces View, long Copies) Run(bool full)
        {
            var admission = new MapSceneAdmission(new());
            var counts = admission.ObserveAcquisition();
            using var active = admission.Enter();
            using var preparation = admission.BeginPreparation();
            var work = new MapAcquisitionWork { FullReservationChecksForTests = full };
            var view = MapScopedSurfaces.Acquire(source, scope, [], work);
            Assert.Equal(work.ReservationKeysCopied, counts.ReservationKeysCopied);
            return (view, work.ReservationKeysCopied);
        }
    }
}
