using System.Collections.Generic;
using System.Linq;
using System.Threading;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.CapacityDemandProbe;

namespace KhaozEngine.Tests.MapDoc;

[Collection("NativeDeviceLifecycle")]
[Trait("Issue", "1649")]
public sealed class NativeMapBuildChargeTests(ITestOutputHelper output)
{
    [Fact]
    public void PreviouslyAdmittedTwoWindowChange_FitsWithoutReservingTheCeiling()
    {
        using var fixture = ResidencyFixture.Placement();
        var state = EmptyState(fixture);
        const long queueBytes = 1024 * 1024;
        var scheduler = new ResidencyScheduler();
        var budgets = new MapRenderBudgets(MaxPlanBytes: queueBytes, MaxQueuedBytes: queueBytes, MaxResidentCpuBytes: 1_080_530);
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), budgets, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        long legacyPeak = residency.Lifetime.CpuBytes + queueBytes;
        var observed = new BuildPeak(residency);
        var workspace = new List<long>();
        residency.ObserveBuildWorkspaceAtWindowEndForTests = workspace.Add;
        residency.SetWindows([ResidencyFixture.Window(30, 34), ResidencyFixture.Window(40, 44)]);
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Equal(2, residency.AcceptedPlans.Count);
        Assert.True(observed.Required > legacyPeak - queueBytes);
        Assert.InRange(observed.Peak, observed.Required, observed.Required * 2);
        Assert.True(observed.Peak < legacyPeak);
        Assert.Equal(new long[] { 0, 0 }, workspace);
        output.WriteLine($"legacy peak={legacyPeak}, live charge peak={observed.Peak}, exact demand={observed.Required}");
    }

    [Fact]
    public void RequiredGrowth_ReclaimsOptionalWorkspaceWhenTheResidentLimitBinds()
    {
        var residency = new MapRenderAdmission(new(MaxResidentCpuBytes: 100));
        using var lease = residency.ReserveCpu(0);
        using var assets = new MapRenderAssetCache();
        var charge = new MapRenderBuildCharge(lease, assets, CancellationToken.None);
        var scene = new MapSceneAdmission(new(MaxPreparedBytes: 150)) { FundResident = charge.Fund };
        bool discarded = false;
        using var optional = scene.OptionalWorkspace(() => discarded = true)!;
        Assert.True(optional.TryReserve(60));
        using var required = scene.Workspace();
        required.Reserve(90);
        Assert.True(discarded);
        Assert.InRange(residency.CpuBytes, required.Bytes, residency.CpuBytes + residency.AvailableCpuBytes);
        Assert.Equal(required.Bytes, scene.WorkspaceBytes);
    }

    [Fact]
    public void ResidentBoundary_UsesTheExactPeakAndUnwindsOneByteBelowIt()
    {
        using var fixture = ResidencyFixture.Placement();
        var state = EmptyState(fixture);
        var scheduler = new ResidencyScheduler();
        var next = ResidencyFixture.Window(30, 34);
        long needed;
        using (var baseline = new MapRenderResidency(state, new ResidencyDevice(), null, scheduler))
        {
            var peak = new BuildPeak(baseline);
            baseline.SetWindows([next]);
            ResidencyFixture.Complete(baseline, scheduler);
            needed = peak.Required;
        }
        using var exact = new MapRenderResidency(state with { Windows = [next] }, new ResidencyDevice(),
            new(MaxResidentCpuBytes: needed), scheduler);
        ResidencyFixture.Complete(exact, scheduler);

        using var shortByOne = new MapRenderResidency(state with { Windows = [next] }, new ResidencyDevice(),
            new(MaxResidentCpuBytes: needed - 1), scheduler);
        scheduler.RunAll();
        var refused = shortByOne.Update();
        Assert.Equal(MapSceneStatus.CapacityExceeded, refused.Transition.Status);
        var capacity = Assert.IsType<MapSceneCapacity>(refused.Transition.Capacity);
        Assert.Equal(nameof(MapRenderBudgets.MaxResidentCpuBytes), capacity.LimitName);
        Assert.Equal(needed, capacity.Requested);
        Assert.Equal(needed - 1, capacity.Allowance);
        Assert.Null(refused.Transition.AcceptedWitness);
        Assert.Equal(0, shortByOne.Lifetime.QueuedBytes);
        Assert.Equal(0, shortByOne.Lifetime.CpuBytes);
    }

    [Theory]
    [InlineData("valid", false)]
    [InlineData("distant", true)]
    public void FinishedSupersededJob_ReturnsItsInventoryBeforeTheNextProposal(string variant, bool sourcePressure)
    {
        using var firstFixture = ResidencyFixture.Placement(NativeRenderAssetFixtures.Create(variant));
        using var nextFixture = ResidencyFixture.Placement(NativeRenderAssetFixtures.Create(variant));
        // Distinct asset allowances give the two empty selections different cache keys.
        var first = EmptyState(firstFixture) with { AssetLimits = new() };
        var next = EmptyState(nextFixture);
        var scheduler = new ResidencyScheduler();
        long needed;
        using (var probe = new MapRenderResidency(next, new ResidencyDevice(), null, scheduler))
        {
            var peak = new BuildPeak(probe);
            ResidencyFixture.Complete(probe, scheduler);
            needed = peak.Required;
        }

        using var residency = new MapRenderResidency(first, new ResidencyDevice(), new(MaxResidentCpuBytes: needed), scheduler);
        scheduler.RunAll();
        Assert.Null(residency.CurrentTransition.AcceptedWitness);
        Assert.NotEmpty(residency.AssetCache.InventoryForTests);
        long sourceAndIdle = MapRenderInventoryAudit.ResidentBytes(residency, [next], []);
        Assert.Equal(sourcePressure, sourceAndIdle > needed);
        using var demand = new CapacityDemandProbe();
        Assert.Equal(MapSceneStatus.Incomplete, residency.RequestReplacement(next).Status);
        scheduler.RunAll();
        ResidencyFixture.Complete(residency, scheduler);
        Assert.Same(next.Source, Assert.Single(residency.AcceptedPlans).Scene.Source);
        Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [next], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
        var resident = demand.For(nameof(MapRenderBudgets.MaxResidentCpuBytes)).ToArray();
        Assert.Contains(resident, row => Read<string>(row, "Site") == "MapRenderAdmission.BuildCpu");
        Assert.DoesNotContain(resident, row => Read<bool>(row, "Refused"));
    }

    [Fact]
    public void BorrowedDecodedInput_KeepsItsOriginalClosureChargedThroughPublicationOrRefusal()
    {
        using var first = ResidencyFixture.Placement();
        using var next = ResidencyFixture.Placement();
        // A roof keeps the peak in the build, which is where BuildPeak reads it.
        next.Document.BuildingIntent = new(1, [], [], [], [])
        { Roofs = [new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "near")] };
        var previous = first.State(ResidencyFixture.Window());
        var accepted = next.State(ResidencyFixture.Window()) with { AssetLimits = new() };
        var proposal = accepted with { Windows = [ResidencyFixture.Window(-2, 2), ResidencyFixture.Window(-3, 3)], AssetLimits = null };
        var scheduler = new ResidencyScheduler();
        long peak;
        using (var reference = Start(long.MaxValue))
        {
            var observed = new BuildPeak(reference);
            Replace(reference);
            peak = observed.Required;
        }
        using (var exact = Start(peak)) Replace(exact);
        using var tight = Start(peak - 1);
        var witness = tight.CurrentTransition.AcceptedWitness;
        var draws = ResidencyFixture.Draw(tight).Draws;
        Assert.NotEmpty(draws);
        using var demand = new CapacityDemandProbe();
        tight.RequestReplacement(proposal);
        scheduler.RunAll();
        var refused = tight.Update().Transition;
        Assert.Equal(MapSceneStatus.CapacityExceeded, refused.Status);
        Assert.Equal(new MapSceneCapacity(nameof(MapRenderBudgets.MaxResidentCpuBytes), peak, peak - 1), refused.Capacity);
        Assert.Single(demand.For(nameof(MapRenderBudgets.MaxResidentCpuBytes)), row => Read<bool>(row, "Refused"));
        Assert.Equal(witness, refused.AcceptedWitness);
        Assert.Equal(draws, ResidencyFixture.Draw(tight).Draws);
        Assert.Equal(0, tight.Lifetime.QueuedBytes);
        Assert.DoesNotContain(tight.AssetCache.InventoryForTests, item => ReferenceEquals(item.Closure, first.Closure));
        Assert.Equal(MapRenderInventoryAudit.ResidentBytes(tight, [accepted], tight.AcceptedPlans), tight.Lifetime.CpuBytes);
        tight.Dispose();
        Assert.Equal(0, tight.Lifetime.CpuBytes);
        output.WriteLine($"Resident peak with both closures={peak}, refusal allowance={peak - 1}");

        MapRenderResidency Start(long allowance)
        {
            var residency = new MapRenderResidency(accepted, new ResidencyDevice { UploadCpuBytes = 0 },
                new(MaxResidentCpuBytes: allowance), scheduler);
            ResidencyFixture.Complete(residency, scheduler);
            residency.RequestReplacement(previous);
            scheduler.RunAll();
            Assert.Contains(residency.AssetCache.InventoryForTests, item => ReferenceEquals(item.Closure, first.Closure));
            return residency;
        }
        void Replace(MapRenderResidency residency)
        {
            residency.RequestReplacement(proposal);
            scheduler.RunAll();
            ResidencyFixture.Complete(residency, scheduler);
            Assert.Equal(2, residency.AcceptedPlans.Count);
            Assert.All(residency.AcceptedPlans, plan => Assert.Same(first.Closure, plan.Input.Assets.Closure));
            Assert.Equal(MapRenderInventoryAudit.ResidentBytes(residency, [proposal], residency.AcceptedPlans), residency.Lifetime.CpuBytes);
        }
    }

    [Fact]
    public void FinishedSupersededJob_LeavesItsDecodedInputsForTheReplacement()
    {
        using var fixture = ResidencyFixture.Placement();
        var state = fixture.State(ResidencyFixture.Window());
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(state, new ResidencyDevice(), null, scheduler);
        scheduler.RunAll();
        Assert.Null(residency.CurrentTransition.AcceptedWitness);
        residency.RequestReplacement(state with { DecodeLimits = new(MaxPeakBytes: 0) });
        scheduler.RunAll();
        ResidencyFixture.Complete(residency, scheduler);
        Assert.NotEmpty(ResidencyFixture.Draw(residency).Draws);
    }

    [Fact]
    public void BorrowedResidentInventory_KeepsTheChargeAfterTheOriginalAdmissionReleasesIt()
    {
        var residency = new MapRenderAdmission(new(MaxResidentCpuBytes: 100));
        var owners = new MapPreparationResidentOwners();
        var original = new MapSceneAdmission(new()) { ResidentOwners = owners };
        var identity = new object();
        using var owned = MapPreparationInventory.Acquire(original, [(identity, 80)]);
        owned.TransferResidentOwnership(residency.ReserveCpu);

        var next = new MapSceneAdmission(new(MaxPreparedBytes: 80)) { ResidentOwners = owners };
        using var borrowingWindow = next.LimitPreparation(80);
        using var borrowed = MapPreparationInventory.Acquire(next, [(identity, 80)]);
        owned.Dispose();
        Assert.Equal(80, residency.CpuBytes);
        Assert.Equal(80, next.RetainedBytes);
        Assert.Equal(0, next.PreparationBytesForResidency);
        borrowed.Dispose();
        Assert.Equal(0, residency.CpuBytes);
        Assert.Equal(0, next.RetainedBytes);
    }

    [Fact]
    public void ResidentInventory_RejectsAChangedSizeForTheSameAllocation()
    {
        var admission = new MapRenderAdmission(new());
        var owners = new MapPreparationResidentOwners();
        var identity = new object();
        using var charge = owners.Register(identity, 80, admission.ReserveCpu);
        Assert.Throws<System.InvalidOperationException>(() => owners.Borrow(identity, 81));
        charge.Dispose();
        Assert.Equal(0, admission.CpuBytes);
    }

    [Fact]
    public void FinalSettlement_RequestsAdditionalRetainedBytesThroughResidentAdmission()
    {
        var residency = new MapRenderAdmission(new(MaxResidentCpuBytes: 100));
        using var lease = residency.ReserveCpu(40);
        using var assets = new MapRenderAssetCache();
        var charge = new MapRenderBuildCharge(lease, assets, CancellationToken.None);
        charge.Settle(100);
        Assert.Equal(100, lease.Bytes);
        var refusal = Assert.Throws<MapSceneCapacityException>(() => charge.Settle(101));
        Assert.Equal(nameof(MapRenderBudgets.MaxResidentCpuBytes), refusal.LimitName);
        Assert.Equal(101, refusal.Requested);
        Assert.Equal(100, refusal.Allowance);
    }

    [Fact]
    public void LegacyAdmissionEnvelope_StillPublishesBesideRetiredUploadInputs()
    {
        using var fixture = ResidencyFixture.Placement();
        const long allowance = 256 * 1024;
        var state = fixture.State(ResidencyFixture.Window()) with { DecodeLimits = new(MaxPeakBytes: 64 * 1024) };
        var scheduler = new ResidencyScheduler();
        var budgets = new MapRenderBudgets(MaxPlanBytes: allowance, MaxQueuedBytes: allowance, MaxAppliesPerUpdate: 32);
        long occupied;
        using (var reference = EmptyAcceptedSet(budgets, out var referenceDevice))
        {
            occupied = reference.Lifetime.CpuBytes;
            referenceDevice.CompleteRetirements();
        }
        using var tight = EmptyAcceptedSet(budgets with
        {
            MaxResidentCpuBytes = occupied + allowance + state.DecodeLimits!.MaxPeakBytes
        }, out var device);
        Assert.Equal(occupied, tight.Lifetime.CpuBytes);
        tight.SetWindows([ResidencyFixture.Window(-3, 3)]);
        ResidencyFixture.Complete(tight, scheduler);
        Assert.NotEmpty(ResidencyFixture.Draw(tight).Draws);
        long beforeRelease = tight.Lifetime.CpuBytes;
        device.CompleteRetirements();
        Assert.True(tight.Lifetime.CpuBytes < beforeRelease);
        device.HoldRetirement = false;

        MapRenderResidency EmptyAcceptedSet(MapRenderBudgets limits, out ResidencyDevice device)
        {
            device = new ResidencyDevice { HoldRetirement = true };
            var residency = new MapRenderResidency(state, device, limits, scheduler);
            ResidencyFixture.Complete(residency, scheduler);
            residency.SetWindows([]);
            ResidencyFixture.Complete(residency, scheduler);
            Assert.True(residency.Lifetime.CpuBytes > MapRenderInventoryAudit.ResidentBytes(residency, [state], residency.AcceptedPlans));
            return residency;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChargedWorker_SupersessionAndDisposalReleaseItsReaders(bool dispose)
    {
        using var fixture = ResidencyFixture.Placement();
        var scheduler = new ResidencyScheduler();
        var device = new ResidencyDevice();
        var initial = fixture.State(ResidencyFixture.Window());
        using var residency = new MapRenderResidency(initial, device, null, scheduler);
        ResidencyFixture.Complete(residency, scheduler);
        var witness = residency.CurrentTransition.AcceptedWitness;
        long acceptedBytes = residency.Lifetime.CpuBytes;
        long replacementEpoch = 0;
        bool intercepted = false;
        residency.ObserveBuildChargeForTests = (bytes, held) =>
        {
            if (intercepted || bytes == 0) return;
            intercepted = true;
            Assert.True(held >= bytes);
            Assert.True(residency.Lifetime.CpuBytes > acceptedBytes);
            if (dispose) { replacementEpoch = -1; residency.Dispose(); }
            else
            {
                Assert.Equal(witness, residency.CurrentTransition.AcceptedWitness);
                using var renderThread = MapSceneAdmission.Suspend();
                replacementEpoch = residency.SetWindows([ResidencyFixture.Window(-3, 3)]).Epoch;
            }
        };
        residency.SetWindows([ResidencyFixture.Window(30, 34)]);
        scheduler.RunAll();
        Assert.NotEqual(0, replacementEpoch);
        if (!dispose)
        {
            Assert.Equal(witness, residency.CurrentTransition.AcceptedWitness);
            Assert.NotEmpty(ResidencyFixture.Draw(residency).Draws);
            ResidencyFixture.Complete(residency, scheduler);
            Assert.Equal(replacementEpoch, residency.CurrentTransition.AcceptedWitness!.Epoch);
            Assert.NotEmpty(ResidencyFixture.Draw(residency).Draws);
            residency.Dispose();
        }
        Assert.Equal(0, residency.Lifetime.CpuBytes);
        Assert.Equal(0, residency.Lifetime.QueuedBytes);
        Assert.Empty(device.Live);
    }

    static MapRenderSourceState EmptyState(ResidencyFixture fixture) =>
        fixture.State(ResidencyFixture.Window(20, 24)) with { DecodeLimits = new(MaxPeakBytes: 4096) };

    sealed class BuildPeak
    {
        internal long Required { get; private set; }
        internal long Peak { get; private set; }

        internal BuildPeak(MapRenderResidency residency)
        {
            residency.ObserveBuildChargeForTests = (bytes, held) =>
            {
                Assert.InRange(bytes, 0, held);
                long cpu = residency.Lifetime.CpuBytes;
                Required = System.Math.Max(Required, cpu - held + bytes);
                Peak = System.Math.Max(Peak, cpu);
            };
        }
    }
}
