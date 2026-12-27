using System;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.MapDoc.Scene;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class NativeMembershipResidencySettlementTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ActiveWindows_ChargeExactUniqueRootInventory(int windows)
    {
        using var native = MembershipAdmissionFixtures.Create();
        using var fixture = new ResidencyFixture(native.Document, native.Assets);
        var a = NativePresentationFixtures.Scope;
        var b = a with { MotionPaddingMetres = 1 };
        var state = fixture.State(windows == 1 ? [a] : [a, b]);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), new(MaxPlanBytes: 67108864), scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(windows, residency.AcceptedPlans.Count);
        Assert.Equal(windows - 1, residency.AcceptedPlans.Sum(p => p.RoofEvaluation.Counts.FootprintCacheHits));
        Assert.Equal(ActiveCpu(state, residency), residency.Lifetime.CpuBytes);
        residency.SetWindows([]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(SourceCpu(state), residency.Lifetime.CpuBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnloadEitherWindow_LeavesExactRemainingObligation(bool unloadFirst)
    {
        using var native = MembershipAdmissionFixtures.Create();
        using var fixture = new ResidencyFixture(native.Document, native.Assets);
        var a = NativePresentationFixtures.Scope;
        var b = a with { MotionPaddingMetres = 1 };
        var state = fixture.State(a, b);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), new(MaxPlanBytes: 67108864), scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        residency.SetWindows([unloadFirst ? b : a]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Single(residency.AcceptedPlans);
        Assert.Equal(ActiveCpu(state, residency), residency.Lifetime.CpuBytes);
        residency.SetWindows([]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(SourceCpu(state), residency.Lifetime.CpuBytes);
        Assert.Equal(0, residency.Lifetime.GpuBytes);
    }

    [Fact]
    public void RecenterWindow_KeepsTheOriginalFootprintThroughSuccessiveBorrowers()
    {
        using var native = MembershipAdmissionFixtures.Create();
        using var fixture = new ResidencyFixture(native.Document, native.Assets);
        var a = NativePresentationFixtures.Scope;
        var b = a with { MotionPaddingMetres = 1 };
        var c = a with { DrawBounds = a.DrawBounds with { MinX = -15, MaxX = 17 } };
        var d = a with { DrawBounds = a.DrawBounds with { MinX = -14, MaxX = 18 } };
        var state = fixture.State(a, b);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), new(MaxPlanBytes: 67108864), scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        Audit();
        residency.SetWindows([b, c]);
        ResidencyFixture.Complete(residency, scheduler);
        Audit();
        Assert.Equal(ActiveCpu(state, residency, imported: 1), residency.Lifetime.CpuBytes);
        var accepted = residency.AcceptedPlans.ToArray();
        var witness = residency.CurrentTransition.AcceptedWitness;
        long before = residency.Lifetime.CpuBytes;
        var refusedD = d with { Surfaces = d.Surfaces with { Limits = d.Surfaces.Limits with { MaxCandidatePatches = 0 } } };
        residency.SetWindows([c, refusedD]);
        scheduler.RunAll();
        var refused = residency.Update();
        Assert.Equal(MapSceneStatus.CapacityExceeded, refused.Transition.Status);
        Assert.Equal("MaxCandidatePatches", refused.Transition.Capacity?.LimitName);
        Assert.Equal(witness, refused.Transition.AcceptedWitness);
        Assert.Equal(accepted, residency.AcceptedPlans);
        Assert.Equal(before, residency.Lifetime.CpuBytes);
        Audit();

        residency.SetWindows([c, d]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(c.Digest, residency.AcceptedPlans[0].Key.ScopeDigest);
        Assert.Equal(d.Digest, residency.AcceptedPlans[1].Key.ScopeDigest);
        Assert.Equal(1, residency.LastBuildReceipt!.KeptAreas);
        // Two borrowing caches remain. The original cache's control has retired.
        Assert.Equal(ActiveCpu(state, residency, imported: 2) - 256, residency.Lifetime.CpuBytes);
        Audit();

        residency.SetWindows([]);
        ResidencyFixture.Complete(residency, scheduler);
        Audit();
        Assert.Equal(SourceCpu(state), residency.Lifetime.CpuBytes);

        void Audit() => Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans),
            residency.Lifetime.CpuBytes);
    }

    [Fact]
    [Trait("Issue", "2321")]
    public void ImportingArea_LeavesALaterAreaTheExactBuildCeilingOfBuildingItsOwnFootprint()
    {
        using var native = MembershipAdmissionFixtures.Create(farFootprint: true);
        using var fixture = new ResidencyFixture(native.Document, native.Assets);
        var b = NativePresentationFixtures.Scope;
        var c = b with { MotionPaddingMetres = 1 };
        var d = new MapSceneScope(new(WorldFrame.Origin, new(192, -16), new(224, 16), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new()), new(192, -16, -16, 224, 16, 16), b.Channels);
        var state = fixture.State(b);
        var scheduler = new ResidencyScheduler();
        // A residency that holds nothing: C builds its own footprint, and that demand is the ceiling.
        long ceiling;
        using (var alone = new MapRenderResidency(state with { Windows = [c, d] }, new ResidencyDevice { UploadCpuBytes = 0 },
            new(MaxPlanBytes: 67108864), scheduler))
        {
            ResidencyFixture.Complete(alone, scheduler);
            Assert.All(alone.AcceptedPlans, plan => Assert.Equal(0, plan.RoofEvaluation.Counts.FootprintCacheHits));
            ceiling = alone.LastBuildReceipt!.PeakPreparedBytes;
        }

        using var residency = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 },
            new(MaxQueuedBytes: ceiling, MaxPlanBytes: 67108864), scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        Audit();
        residency.SetWindows([b, c, d]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(1, residency.LastBuildReceipt!.KeptAreas);
        Assert.Equal([0L, 1L, 0L], residency.AcceptedPlans.Select(plan => plan.RoofEvaluation.Counts.FootprintCacheHits));
        Audit();
        residency.SetWindows([c, d]);
        ResidencyFixture.Complete(residency, scheduler);
        Audit();
        residency.SetWindows([]);
        ResidencyFixture.Complete(residency, scheduler);
        Audit();
        Assert.Equal(SourceCpu(state), residency.Lifetime.CpuBytes);

        void Audit() => Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans),
            residency.Lifetime.CpuBytes);
    }

    static long SourceCpu(MapRenderSourceState state) => state.Source.Data.CaptureWork.RetainedBytes +
        state.Extents.MetadataBytes + state.Closure.CapturedResources.Sum(r => (long)r.ByteLength);

    static long ActiveCpu(MapRenderSourceState state, MapRenderResidency residency, int imported = 0) =>
        SourceCpu(state) + 512 + imported * 512L +
        NativeMembershipResidencyInventory.Preparation(residency.AcceptedPlans, MembershipAdmissionFixtures.Cells);

    [Fact]
    public void RecenteredArea_BorrowsAWindowFootprintAcrossDifferentCapturedViews()
    {
        using var native = MembershipAdmissionFixtures.Create();
        var closure = NativeRenderAssetFixtures.Presentation();
        native.Document.NativeAssets = closure.Roots.ToList();
        native.Document.NumericIdHighWaterMark = 1;
        native.Document.Placements = [new MapPlacement { Id = "c-only", AssetId = "object", Kind = "invented",
            NumericId = 1, X = 40, Y = 1, Z = 2 }];
        using var fixture = new ResidencyFixture(native.Document, closure);
        var a = NativePresentationFixtures.Scope;
        var b = a with { MotionPaddingMetres = 1 };
        var c = a with { DrawBounds = a.DrawBounds with { MaxX = 48 } };
        var state = fixture.State(a, b);
        var scheduler = new ResidencyScheduler();
        long coldPeak;
        using (var cold = new MapRenderResidency(state with { Windows = [c] }, new ResidencyDevice { UploadCpuBytes = 0 },
            new(MaxPlanBytes: 67108864), scheduler))
        {
            ResidencyFixture.Complete(cold, scheduler);
            coldPeak = cold.LastBuildReceipt!.PeakPreparedBytes;
        }
        using var residency = new MapRenderResidency(state, new ResidencyDevice { UploadCpuBytes = 0 },
            new(MaxPlanBytes: coldPeak, MaxDisposalsPerUpdate: 64), scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var original = residency.AcceptedPlans[1];
        Audit();

        residency.SetWindows([b, c]);
        ResidencyFixture.Complete(residency, scheduler);
        var incoming = residency.AcceptedPlans[1];
        Assert.NotEqual(original.Scene.SurfaceView.Witness.SnapshotId, incoming.Scene.SurfaceView.Witness.SnapshotId);
        Assert.Same(original.Inventory, residency.AcceptedPlans[0].Inventory);
        Assert.Equal(1, incoming.RoofEvaluation.Counts.FootprintCacheHits);
        Audit();

        residency.SetWindows([c]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Same(incoming.Inventory, Assert.Single(residency.AcceptedPlans).Inventory);
        Assert.Equal(1, Assert.Single(residency.AcceptedPlans).RoofEvaluation.Counts.FootprintCacheHits);
        Audit();
        residency.SetWindows([]);
        ResidencyFixture.Complete(residency, scheduler);
        Audit();
        Assert.Equal(SourceCpu(state), residency.Lifetime.CpuBytes);

        void Audit() => Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans),
            residency.Lifetime.CpuBytes);
    }
}
