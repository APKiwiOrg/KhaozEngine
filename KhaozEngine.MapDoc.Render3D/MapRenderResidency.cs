using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.Render3D;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Generation-owned composite residency. Draws and their witness change together after every resource is ready.</summary>
public sealed partial class MapRenderResidency : IDisposable
{
    readonly object _gate = new();
    readonly MapRenderBudgets _budgets;
    readonly MapRenderAdmission _admission;
    readonly MapRenderBuildQueue _queue;
    readonly MapPreparationResidentOwners _residentOwners = new();
    readonly Dictionary<MapSceneData, MapRenderAdmission.CpuLease> _metadataCharges = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<MapAssetExtentProofSet, MapRenderAdmission.CpuLease> _proofCharges = new(ReferenceEqualityComparer.Instance);
    readonly ConditionalWeakTable<MapAssetClosure, MapRenderAdmission.CpuLease> _encodedCharges = new();
    readonly List<Pending> _cancelled = [];
    readonly Queue<Owner> _retired = new();
    readonly Dictionary<Identity, Owner> _owners = new();
    readonly Dictionary<MapResourceReference, Owner> _acceptedReferences = new();
    internal (object Identity, int Capacity)[] RecordingStorageForTests => _recording.StorageForTests;
    internal long RecordingChargeBytesForTests => _recordingCharge?.Bytes ?? 0;
    internal int RecordingCapacityForTests => _recordingCapacity;
    readonly CompositeSink _recording = new();
    MapRenderAdmission.CpuLease? _recordingCharge;
    int _recordingCapacity;
    MapRenderReadiness? _lastReadiness;
    Pending? _pending;
    Batch? _accepted;
    MapRenderSourceState? _acceptedState;
    MapRenderTransition _transition = new(0, MapSceneStatus.Incomplete, null, null);
    bool _disposed;
    public IMapRenderDevice Device { get; }
    public MapRenderSourceState DesiredState { get; private set; }
    public MapRenderLifetime Lifetime { get; } = new();
    internal MapRenderTransition CurrentTransition => _transition;
    internal MapRenderBuildReceipt? LastBuildReceipt { get; private set; }
    internal MapRenderAssetCache AssetCache { get; }
    internal Action<long, long>? ObserveBuildChargeForTests { get; set; }
    internal Action<long>? ObserveBuildWorkspaceAtWindowEndForTests { get; set; }
    internal Action<IReadOnlyList<MapRenderPlan>, long, bool>? ObserveBuildInventoryForTests { get; set; }
    internal IReadOnlyList<MapRenderPlan> AcceptedPlans => _accepted?.Plans ?? [];
    public MapRenderResidency(MapRenderSourceState initial, IMapRenderDevice device, MapRenderBudgets? budgets = null)
        : this(initial, device, budgets, TaskScheduler.Default) { }
    internal MapRenderResidency(MapRenderSourceState initial, IMapRenderDevice device, MapRenderBudgets? budgets, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(initial); ArgumentNullException.ThrowIfNull(device); ArgumentNullException.ThrowIfNull(scheduler);
        _budgets = budgets ?? new(); _budgets.Validate(); Device = device; DesiredState = initial;
        _admission = new(_budgets, Lifetime); AssetCache = new(_admission); _queue = new(_budgets, Lifetime, scheduler);
        RequestReplacement(initial);
    }
    public MapRenderTransition RequestReplacement(MapRenderSourceState proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        lock (_gate)
        {
            RequireLive(); long epoch = checked(_transition.Epoch + 1);
            CancelPending();
            DrainCancelled(); TrimRetention();
            try
            {
                Validate(proposal);
                proposal = proposal with { Windows = Array.AsReadOnly(proposal.Windows.ToArray()) };
                DesiredState = proposal;
                var witness = Witness(proposal, epoch, null);
                _pending = new(proposal, epoch, proposal.Windows.Select(scope => scope.Digest).Distinct(StringComparer.Ordinal).Count());
                _transition = new(epoch, MapSceneStatus.Incomplete, _transition.AcceptedWitness, witness);
                Schedule();
            }
            catch (Exception error) when (Refusal(error) is not null)
            {
                if (_pending is null)
                    LastBuildReceipt = new MapRenderBuildProgress(epoch, proposal.Windows?.Count ?? 0).Finish(MapRenderBuildEnd.Refused);
                CancelPending(MapRenderBuildEnd.Refused);
                Refuse(Refusal(error)!.Value, epoch, error);
            }
            return _transition;
        }
    }
    public MapRenderTransition Invalidate(MapRenderSourceState proposal, MapNativeEditEffects effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        lock (_gate)
        {
            RequireLive();
            foreach (var plan in AcceptedPlans) MapFoliageRenderCache.For(plan.FoliageContext).Invalidate(effects);
            return RequestReplacement(proposal);
        }
    }
    public MapRenderTransition SetWindows(IReadOnlyList<MapSceneScope> scopes)
    { ArgumentNullException.ThrowIfNull(scopes); lock (_gate) return RequestReplacement(DesiredState with { Windows = Array.AsReadOnly(scopes.ToArray()) }); }
    public MapRenderReadiness Update()
    {
        lock (_gate)
        {
            RequireLive(); DrainCancelled();
            try
            {
                Schedule();
                if (_pending is { Job.Completion.IsCompleted: true } pending && pending.Batch is null)
                {
                    PrepareCompleted(pending);
                }
                if (_pending?.Batch is not null) Advance(_pending);
            }
            catch (Exception error) when (Refusal(error) is not null)
            {
                long epoch = _transition.Epoch; CancelPending(MapRenderBuildEnd.Refused); Refuse(Refusal(error)!.Value, epoch, error);
                DrainCancelled();
            }
            DrainRetirement(); AssetCache.TryTrim(); TrimRetention();
            return SnapshotReadiness();
        }
    }
    void PrepareCompleted(Pending pending)
    {
        var plans = pending.Job!.Completion.GetAwaiter().GetResult();
        _queue.Remove(pending.Job);
        pending.Batch = new(plans, pending.SourceCharge!);
        pending.SourceCharge = null;
        pending.Job = null;
        Fence(pending);
        _transition = _transition with { PendingWitness = Witness(pending.State, pending.Epoch, plans) };
        foreach (var resource in plans.SelectMany(p => p.Resources))
        {
            var id = Identity.Of(resource);
            if (pending.Resources.ContainsKey(id)) continue;
            pending.Resources.Add(id, resource);
            if (_owners.TryGetValue(id, out var existing)) pending.Owners.Add(id, existing);
        }
        if (Device is MapScene3DSink sink) sink.Declare(plans.SelectMany(p => p.Resources),
            plans.SelectMany(p => p.Resources).Where(r => pending.Owners.ContainsKey(Identity.Of(r)))
                .ToDictionary(r => r.Reference, r => pending.Owners[Identity.Of(r)].Handle));
    }
    void Validate(MapRenderSourceState state)
    {
        ArgumentNullException.ThrowIfNull(state.Source); ArgumentNullException.ThrowIfNull(state.Closure);
        ArgumentNullException.ThrowIfNull(state.Extents); ArgumentNullException.ThrowIfNull(state.Policy); ArgumentNullException.ThrowIfNull(state.Windows);
        if (!ReferenceEquals(state.Source.Data.Assets, state.Closure) || state.Source.ClosureHash != state.Closure.Hash || state.Extents.ClosureHash != state.Closure.Hash ||
            state.Source.RenderExtentsDigest != state.Extents.Digest || state.Source.WithRenderExtents(state.Extents).Source is null)
            throw new MapRenderAssetRefusal(MapRenderAssetStatus.Invalid, "Replacement requires the exact complete proof-bound source and closure.");
        if (DemandDiagnostics.Check(this, "MapRenderResidency.MaxActiveWindows.1", "MaxActiveWindows", 0, state.Windows.Count, _budgets.MaxActiveWindows, state.Windows.Count > _budgets.MaxActiveWindows, CapacityDemandLifetime.Inventory, allowanceSource: _budgets))
            throw new MapSceneCapacityException(nameof(MapRenderBudgets.MaxActiveWindows), state.Windows.Count, _budgets.MaxActiveWindows);
        foreach (var window in state.Windows) window.Validate();
        foreach (string id in state.Policy.MaterialResourceIds.Concat(state.Policy.TerrainMaterials.Values)) state.Closure.GetResource(id);
        foreach (string id in state.Policy.AnimatedAssets) state.Closure.GetAsset(id);
    }
    void Schedule()
    {
        if (_pending is { Job: null, Batch: null } pending) SchedulePending(pending);
    }
    void SchedulePending(Pending pending)
    {
        long bytes = Math.Min(_budgets.MaxQueuedBytes, pending.State.Source.Data.Limits.MaxPreparedBytes);
        int windows = pending.State.Windows.Count;
        if (windows == 0) bytes = 0;
        else if (_budgets.MaxPlanBytes <= bytes / windows) bytes = _budgets.MaxPlanBytes * windows;
        if (!_queue.CanEnqueue(1, bytes)) return;
        pending.SourceCharge = RetainSource(pending.State);
        var charge = _admission.CreateBuildLease();
        pending.Job = _queue.Enqueue(1, bytes, token => Build(pending, bytes, charge, token), charge);
    }
    // Queue and scene ceilings are separate origins of the build's preparation allowance.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void DeriveBuild(MapSceneLimits buildLimits, string name, MapSceneLimits declared)
    {
        CapacityDemandOrigin[] origins = [.. MapDemandOrigins.Of(declared, nameof(MapSceneLimits.MaxPreparedBytes), declared.MaxPreparedBytes),
            new(nameof(MapRenderBudgets.MaxQueuedBytes), 0, _budgets.MaxQueuedBytes, _budgets)];
        MapDemandOrigins.Derive(buildLimits, nameof(MapSceneLimits.MaxPreparedBytes), origins);
        if (name != nameof(MapSceneLimits.MaxPreparedBytes)) MapDemandOrigins.Derive(buildLimits, name, origins);
    }
    MapRenderPlan[] Build(Pending pending, long bytes, MapRenderAdmission.CpuLease lease, CancellationToken token)
    {
        pending.Progress.Start(Lifetime.CpuBytes);
        var plans = new List<MapRenderPlan>();
        var ordered = new List<(MapRenderPlan? Fresh, string Digest)>();
        Dictionary<MapSceneScope, string> keep;
        lock (_gate)
        {
            Fence(pending);
            keep = MapRenderPlanReuse.Select(_acceptedState, AcceptedPlans, pending.State);
        }
        var seenScopes = new HashSet<string>(StringComparer.Ordinal);
        var source = pending.State.Source;
        var buildLimits = source.Data.Limits with { MaxPreparedBytes = Math.Min(bytes, source.Data.Limits.MaxPreparedBytes) };
        string buildName = bytes < source.Data.Limits.MaxPreparedBytes && bytes == _budgets.MaxQueuedBytes ? nameof(MapRenderBudgets.MaxQueuedBytes) : nameof(MapSceneLimits.MaxPreparedBytes);
        if (DemandDiagnostics.IsObserved) DeriveBuild(buildLimits, buildName, source.Data.Limits);
        var charge = new MapRenderBuildCharge(lease, AssetCache, token, pending.Progress);
        var admission = new MapSceneAdmission(buildLimits, preparationLimitName: buildName)
        { FundResident = charge.Fund, ResidentOwners = _residentOwners };
        admission.PeakChanged = pending.Progress.Prepared;
        if (keep.Count > 0) admission.BorrowMembership = (scene, footprint) =>
        {
            lock (_gate)
            {
                Fence(pending);
                foreach (var plan in AcceptedPlans)
                    if (keep.ContainsValue(plan.Key.ScopeDigest) &&
                        MapMembershipProductCache.Borrow(plan.PreparationOwnership!.Admission, scene, footprint) is { } product)
                        return product;
                return null;
            }
        };
        if (ObserveBuildChargeForTests is { } observe) admission.ResidentAllocationObserved = bytes => observe(bytes, lease.Bytes);
        using var buildDemandScope = DemandDiagnostics.Enter(admission, "MapRenderResidency.Build");
        using var activation = admission.Enter();
        try
        {
            foreach (var scope in pending.State.Windows)
            {
                token.ThrowIfCancellationRequested();
                if (keep.TryGetValue(scope, out string? keptDigest))
                {
                    if (seenScopes.Add(keptDigest))
                    {
                        ordered.Add((null, keptDigest));
                        pending.Progress.KeepArea();
                    }
                    continue;
                }
                if (plans.Count != 0) SettleWindow(final: false);
                using var demandScope = DemandDiagnostics.Enter(admission, "MapRenderResidency.Window");
                using var window = admission.LimitPreparation(_budgets.MaxPlanBytes, nameof(MapRenderBudgets.MaxPlanBytes));
                string scopeDigest = scope.Digest;
                if (!seenScopes.Add(scopeDigest)) continue;
                MapRenderContextLease? contextOwner;
                lock (_gate)
                {
                    Fence(pending);
                    contextOwner = AcceptedPlans.FirstOrDefault(p => ReferenceEquals(p.Scene.Source, source) && p.Key.SourceGeneration == source.SourceGeneration &&
                        p.Key.ClosureHash == source.ClosureHash && p.Key.ScopeDigest == scopeDigest && p.Input.ProofDigest == pending.State.Extents.Digest)?.RetainContext();
                }
                try
                {
                    long reused = contextOwner?.CpuBytes ?? 0;
                    using var reusedContextView = admission.ReferenceWindow(reused);
                    using var attempt = admission.BeginPreparation();
                    var result = MapSceneAcquisition.Run(source, scope, admission);
                    if (result.Scene is not { } scene) throw new MapSceneSourceException(result.Status, string.Join("\n", result.Findings), result.Capacity);
                    if (contextOwner is null)
                    {
                        var captured = MapRenderPlan.CaptureFoliage(source, scope);
                        var receipt = captured.PreparationOwnership ?? throw new InvalidOperationException("Captured context has no ownership receipt.");
                        receipt.TransferResidentDependencies(charge.Split);
                        contextOwner = new(captured, charge.Split(receipt.OwnedBytes));
                        receipt.MarkAlreadyResident();
                        attempt.Publish(receipt);
                    }
                    var context = contextOwner.Context;
                    var routing = MapPlacementRouting.Create(scene, pending.State.Policy.Placements, pending.State.Policy.AnimatedAssets).Routing
                        ?? throw new MapRenderAssetRefusal(MapRenderAssetStatus.Invalid, "Composite routing refused before selected decode.");
                    var cells = MapPlacementCellInventory.Capture(scene, routing);
                    var selected = MapRenderPlan.SelectedAssets(scene, context, cells);
                    var materials = MapRenderPlan.SelectedMaterials(scene, pending.State.Policy);
                    lock (_gate) Fence(pending);
                    token.ThrowIfCancellationRequested();
                    var decode = new MapRenderDecodeAllowance(admission, _admission, _budgets, pending.State.DecodeLimits);
                    var loaded = AssetCache.Acquire(pending.State.Closure, selected, materials, pending.State.Extents, decode.Budget, token,
                        pending.SourceCharge!.Encoded, pending.State.AssetLimits, charge);
                    if (loaded.Capacity is { } capacity) throw new MapSceneCapacityException(decode.Resolve(capacity));
                    if (loaded.Input is not { } input) throw new MapRenderAssetRefusal(loaded.Status, loaded.Detail ?? "Selected input refused.") { BackendFailure = loaded.BackendFailure };
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var plan = MapRenderPlan.Prepare(source, scene, input, pending.State.Policy, pending.Epoch, admission, context, contextOwner,
                            retained => contextOwner!.Own(charge.Split(retained)), cells);
                        attempt.Publish(scene.PreparationOwnership!); attempt.Publish(plan.PreparationOwnership!);
                        plans.Add(plan); ordered.Add((plan, scopeDigest)); contextOwner = null;
                    }
                    catch { if (!plans.Any(p => ReferenceEquals(p.Input, input))) input.Dispose(); throw; }
                }
                finally { contextOwner?.Dispose(); }
            }
            token.ThrowIfCancellationRequested();
            SettleWindow(final: true);
            admission.ReportRetained();
            MapMembershipProductCache.FundRoots(admission, charge.Split);
            return BindPlans(pending, ordered, plans, lease, charge);
        }
        catch { foreach (var plan in plans) plan.Dispose(); throw; }
        finally
        {
            admission.ResidentAllocationObserved = null; admission.FundResident = null;
            admission.PeakChanged = null; admission.BorrowMembership = null;
        }

        void SettleWindow(bool final)
        {
            long inventory = admission.PreparationBytesForResidency;
            charge.Settle(final ? MapRenderPreparationInventory.Bytes(plans) : inventory, bytes);
            if (plans.Count == 0) return;
            ObserveBuildWorkspaceAtWindowEndForTests?.Invoke(admission.WorkspaceBytes);
            ObserveBuildInventoryForTests?.Invoke(plans, inventory, final);
        }
    }
    MapRenderPlan[] BindPlans(Pending pending, List<(MapRenderPlan? Fresh, string Digest)> ordered,
        List<MapRenderPlan> fresh, MapRenderAdmission.CpuLease lease, MapRenderBuildCharge charge)
    {
        var bound = new MapRenderPlan[ordered.Count];
        lock (_gate)
        {
            Fence(pending);
            try
            {
                for (int i = 0; i < bound.Length; i++)
                {
                    var (plan, digest) = ordered[i];
                    if (plan is not null) { bound[i] = plan; continue; }
                    var accepted = AcceptedPlans.First(p => p.Key.ScopeDigest == digest);
                    var bindingCharge = charge.Bind(MapRenderPlanBinding.Bytes(accepted));
                    try { bound[i] = accepted.Bind(pending.Epoch, bindingCharge); }
                    catch { bindingCharge.Dispose(); throw; }
                }
                _ = new MapRenderPlanArena(lease, fresh);
                return bound;
            }
            catch
            {
                for (int i = 0; i < bound.Length; i++)
                    if (ordered[i].Fresh is null) bound[i]?.Dispose();
                throw;
            }
        }
    }
    void Advance(Pending pending)
    {
        Fence(pending);
        if (!pending.UploadsAdmitted)
        {
            pending.UploadAdmission ??= MapRenderUploadPreflight.Measure(pending.Resources.Where(p => !pending.Owners.ContainsKey(p.Key)).Select(p => Device.MeasureUploadCapacity(p.Value)),
                _budgets, pending.Batch!.Plans.Sum(p => p.Resources.Count), _recordingCapacity);
            var capacity = pending.UploadAdmission.Validate(Lifetime, _admission.HasRetiringUploads || _cancelled.Count > 0 || _retired.Count > 0);
            if (capacity is not null) { PendingCapacity(capacity); return; }
            pending.UploadsAdmitted = true;
        }
        foreach (var upload in pending.Uploads.Values) _ = upload.Ready;
        if (pending.PublishNext)
        {
            Publish(pending); return;
        }
        int applies = 0;
        foreach (var (id, resource) in pending.Resources)
        {
            if (pending.Owners.ContainsKey(id) || pending.Uploads.ContainsKey(id)) continue;
            if (DemandDiagnostics.Check(this, "MapRenderResidency.Applies", nameof(MapRenderBudgets.MaxAppliesPerUpdate), applies, 1, _budgets.MaxAppliesPerUpdate, applies >= _budgets.MaxAppliesPerUpdate, allowanceSource: _budgets)) break;
            Fence(pending);
            if (Device is IMapRenderUploadDependencies dependencies && !dependencies.CanBeginUpload(resource)) continue;
            var demand = Device.MeasureUpload(resource);
            using var reservation = _admission.TryReserve(demand, out var capacity, pending.Progress);
            if (reservation is null) { PendingCapacity(capacity!); break; }
            // The upload may retain CPU inputs after cancellation until its renderer destruction callback.
            var borrow = pending.Batch!.Plans.First(p => p.Resources.Any(r => r.Reference == resource.Reference)).Input.Retain();
            reservation.OnRelease(borrow.Dispose);
            try { pending.Uploads.Add(id, new(Device.BeginUpload(resource, reservation), reservation)); }
            catch { reservation.Dispose(); throw; }
            applies++;
        }
        long available = _budgets.MaxUploadBytesPerUpdate;
        foreach (var upload in pending.Uploads.Values)
        {
            Fence(pending);
            long written = upload.Advance(available);
            if (DemandDiagnostics.Check(this, "MapRenderResidency.UploadBytes", nameof(MapRenderBudgets.MaxUploadBytesPerUpdate), _budgets.MaxUploadBytesPerUpdate - available, written, _budgets.MaxUploadBytesPerUpdate, written < 0 || written > available, allowanceSource: _budgets)) throw new InvalidOperationException("Device exceeded its incremental upload allowance.");
            available -= written; Lifetime.Uploaded(written);
            _ = upload.Ready;
        }
        PublishDependencies(pending);
        pending.PublishNext = pending.Owners.Count + pending.Uploads.Count == pending.Resources.Count && pending.Uploads.Values.All(u => u.Ready);
    }
    void Publish(Pending pending)
    {
        Fence(pending);
        foreach (var (id, upload) in pending.Uploads)
        {
            Fence(pending);
            var handle = upload.Publish();
            var owner = new Owner(id, handle);
            pending.Owners.Add(id, owner); pending.Created.Add(owner);
        }
        var references = new Dictionary<MapResourceReference, Owner>();
        foreach (var plan in pending.Batch!.Plans)
            foreach (var resource in plan.Resources) references.Add(resource.Reference, pending.Owners[Identity.Of(resource)]);
        PrepareRecording(references.Count);
        foreach (var plan in pending.Batch.Plans) plan.AcceptClusters();
        var old = _accepted;
        var oldOwners = _owners.Values.ToArray(); _owners.Clear();
        foreach (var pair in pending.Owners) _owners.Add(pair.Key, pair.Value);
        _acceptedReferences.Clear(); foreach (var pair in references) _acceptedReferences.Add(pair.Key, pair.Value);
        if (Device is MapScene3DSink sink) sink.AcceptReferences(_acceptedReferences.Keys);
        _accepted = pending.Batch; pending.Batch = null; _acceptedState = pending.State;
        _transition = new(pending.Epoch, MapSceneStatus.CompleteForScope, _transition.PendingWitness! with { CompleteForScope = true }, null);
        LastBuildReceipt = pending.Progress.Finish(MapRenderBuildEnd.Published);
        _pending = null;
        foreach (var upload in pending.Uploads.Values) upload.Dispose();
        pending.Uploads.Clear(); pending.Resources.Clear();
        foreach (var plan in _accepted.Plans) plan.ReleaseBindingRows();
        foreach (var owner in oldOwners) if (!_owners.ContainsKey(owner.Identity)) _retired.Enqueue(owner);
        old?.Dispose();
    }
    void PrepareRecording(int references)
    {
        if (references == _recordingCapacity ||
            (references < _recordingCapacity && references != 0 && references * 2L >= _recordingCapacity)) return;
        // Both backing stores coexist during replacement. Reserve before allocating, then drop the old maps
        // before returning their credit, including when an empty publication releases the high-water capacity.
        using var charge = _admission.ReserveCpu(references == 0 ? 0 : checked(512L + references * 512L));
        _recording.Prepare(references);
        _recordingCharge?.Dispose(); _recordingCharge = references == 0 ? null : charge.Retain(); _recordingCapacity = references;
    }
    public bool TryGetHandle(MapResourceReference resource, out MapRenderHandle handle)
    {
        lock (_gate)
        { RequireLive(); if (_acceptedReferences.TryGetValue(resource, out var owner)) { handle = owner.Handle; return true; } handle = default; return false; }
    }
    public void Record(MapFrameState frame, IMapDrawSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (_gate)
        {
            RequireLive();
            _recording.Reset(sink, _acceptedReferences);
            var plans = _accepted?.Plans;
            if (plans is null) return;
            foreach (var plan in plans) _recording.Register(plan);
            foreach (var plan in plans) plan.Record(frame, _recording);
        }
    }
    void Fence(Pending pending)
    {
        if (_disposed || !ReferenceEquals(pending, _pending) || pending.Epoch != _transition.Epoch)
            throw new OperationCanceledException("Scene generation was superseded.");
    }
    void CancelPending(MapRenderBuildEnd end = MapRenderBuildEnd.Superseded)
    {
        if (_pending is not { } pending) return;
        pending.Job?.Cancellation.Cancel(); _cancelled.Add(pending); _pending = null;
        LastBuildReceipt = pending.Progress.Finish(end);
        foreach (var upload in pending.Uploads.Values) upload.Dispose(); pending.Uploads.Clear();
        foreach (var owner in pending.Created) _retired.Enqueue(owner); pending.Created.Clear();
        pending.Resources.Clear();
        if (pending.Batch is not null && Device is MapScene3DSink sink) sink.AcceptReferences(_acceptedReferences.Keys);
    }
    void DrainCancelled()
    {
        for (int i = _cancelled.Count - 1; i >= 0; i--)
        {
            var pending = _cancelled[i];
            if (pending.Job is { } job)
            {
                if (!job.Completion.IsCompleted) continue;
                if (LastBuildReceipt is { } last && last.Epoch == pending.Epoch)
                    LastBuildReceipt = pending.Progress.Finish(last.End);
                if (job.Completion.IsCompletedSuccessfully) foreach (var plan in job.Completion.Result) plan.Dispose();
                else { _ = job.Completion.Exception; job.Charge.Dispose(); }
                _queue.Remove(job);
            }
            pending.Batch?.Dispose(); pending.SourceCharge?.Dispose(); _cancelled.RemoveAt(i);
        }
    }
    void DrainRetirement()
    { for (int i = 0; !DemandDiagnostics.Check(this, "MapRenderResidency.Disposals", nameof(MapRenderBudgets.MaxDisposalsPerUpdate), i, 1, _budgets.MaxDisposalsPerUpdate, i >= _budgets.MaxDisposalsPerUpdate, allowanceSource: _budgets) && _retired.TryDequeue(out var owner); i++) Device.Release(owner.Handle); }
    void PendingCapacity(MapSceneCapacity capacity)
    {
        if (_transition.Capacity != capacity)
            _transition = _transition with { Capacity = capacity, Findings = [capacity.Message] };
    }
    void Refuse(MapSceneStatus status, long epoch, Exception error)
    {
        if (_acceptedState is not null) DesiredState = _acceptedState; _transition = new(epoch, status, _transition.AcceptedWitness, null)
        { Capacity = MapSceneCapacity.From(error), BackendFailure = MapRenderAssets.BackendFailure(error), Findings = Array.AsReadOnly(new[] { error.Message }) };
    }
    static MapSceneStatus? Refusal(Exception error) => error switch
    {
        MapRenderAssetRefusal { Status: MapRenderAssetStatus.CapacityExceeded } or MapSceneCapacityException or OverflowException => MapSceneStatus.CapacityExceeded,
        MapRenderAssetRefusal { Status: MapRenderAssetStatus.Stale } => MapSceneStatus.Stale,
        MapRenderAssetRefusal { Status: MapRenderAssetStatus.NotRepresentable } => MapSceneStatus.NotRepresentable,
        MapSceneSourceException source => source.Status,
        MapRenderAssetRefusal or MapDocumentException or ArgumentException or InvalidOperationException => MapSceneStatus.Invalid,
        _ => null
    };
    static MapSceneWitness Witness(MapRenderSourceState state, long epoch, IReadOnlyList<MapRenderPlan>? plans)
    {
        string scope = MapPlacementDigest.Hash(w =>
        { w.WriteStartArray(); foreach (string digest in state.Windows.Select(s => s.Digest).Distinct().Order(StringComparer.Ordinal)) w.WriteStringValue(digest); w.WriteEndArray(); });
        MapSceneResourceKey[] Keys(Func<MapSceneWitness, IReadOnlyList<MapSceneResourceKey>> get) =>
            plans?.SelectMany(p => get(p.Inventory.Witness)).Distinct().OrderBy(k => k.Kind, StringComparer.Ordinal).ThenBy(k => k.Id, StringComparer.Ordinal).ToArray() ?? [];
        return new(state.Closure.Hash, state.Source.SourceGeneration, scope, Keys(w => w.Required), Keys(w => w.Present),
            Keys(w => w.KnownEmpty), Keys(w => w.Unavailable), false, false)
        { RenderExtentsDigest = state.Extents.Digest, PolicyDigest = state.Policy.Digest, Epoch = epoch };
    }
    void RequireLive() => ObjectDisposedException.ThrowIf(_disposed, this);
    public void Dispose()
    {
        Pending[] waiting;
        lock (_gate)
        {
            if (_disposed) return; _disposed = true; CancelPending(); waiting = _cancelled.ToArray();
        }
        // A queued or held worker owns its readers until completion. Dispose never waits on a caller scheduler.
        foreach (var pending in waiting)
            if (pending.Job is { } job && !job.Completion.IsCompleted)
                _ = job.Completion.ContinueWith(_ =>
                {
                    lock (_gate)
                    {
                        DrainCancelled();
                        if (_cancelled.Count == 0) AssetCache.Dispose(); else AssetCache.TryTrim();
                        TrimRetention();
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        lock (_gate)
        {
            DrainCancelled();
            foreach (var owner in _owners.Values) _retired.Enqueue(owner); _owners.Clear(); _acceptedReferences.Clear();
            while (_retired.TryDequeue(out var owner)) Device.Release(owner.Handle);
            _accepted?.Dispose(); _accepted = null;
            _recording.Clear(); _recordingCharge?.Dispose(); _recordingCharge = null; _recordingCapacity = 0;
            if (_cancelled.Count == 0) AssetCache.Dispose(); else AssetCache.TryTrim();
            foreach (var lease in _metadataCharges.Values.Concat(_proofCharges.Values)) lease.Dispose();
            _metadataCharges.Clear(); _proofCharges.Clear(); _encodedCharges.Clear();
        }
    }
    SourceRetention RetainSource(MapRenderSourceState state)
    {
        MapRenderAdmission.CpuLease? metadata = null, proof = null, encoded = null;
        try
        {
            metadata = Retain(_metadataCharges, state.Source.Data, state.Source.Data.CaptureWork.RetainedBytes);
            proof = Retain(_proofCharges, state.Extents, state.Extents.MetadataBytes);
            encoded = RetainEncoded(state.Closure);
            return new(metadata, proof, encoded);
        }
        catch { metadata?.Dispose(); proof?.Dispose(); encoded?.Dispose(); TrimRetention(); throw; }
        MapRenderAdmission.CpuLease Retain<T>(Dictionary<T, MapRenderAdmission.CpuLease> entries, T key, long bytes) where T : notnull
        {
            if (!entries.TryGetValue(key, out var lease))
            {
                lease = ReserveSourceCpu(bytes);
                entries.Add(key, lease);
            }
            return lease.Retain();
        }
    }
    MapRenderAdmission.CpuLease RetainEncoded(MapAssetClosure closure)
    {
        // The index must not keep encoded credit alive after the last source or cache reader releases it.
        if (_encodedCharges.TryGetValue(closure, out var previous) && previous.TryRetainLive() is { } retained)
            return retained;
        var lease = ReserveSourceCpu(closure.CapturedResources.Sum(r => (long)r.ByteLength));
        _encodedCharges.AddOrUpdate(closure, lease);
        return lease;
    }
    MapRenderAdmission.CpuLease ReserveSourceCpu(long bytes)
    {
        if (_admission.TryReserveCpu(bytes, out _, reportRefusal: false) is { } lease) return lease;
        AssetCache.TryTrim();
        return _admission.ReserveCpu(bytes);
    }
    void TrimRetention()
    {
        Trim(_metadataCharges); Trim(_proofCharges);
        static void Trim<T>(Dictionary<T, MapRenderAdmission.CpuLease> entries) where T : notnull
        {
            foreach (var pair in entries)
                if (pair.Value.OwnerCount == 1) { pair.Value.Dispose(); entries.Remove(pair.Key); }
        }
    }
    sealed class SourceRetention(MapRenderAdmission.CpuLease metadata, MapRenderAdmission.CpuLease proof,
        MapRenderAdmission.CpuLease encoded) : IDisposable
    {
        internal MapRenderAdmission.CpuLease Encoded => encoded;
        public void Dispose() { metadata.Dispose(); proof.Dispose(); encoded.Dispose(); }
    }
    readonly record struct Identity(MapRenderKey Key, string Digest, MapBox3 Bounds)
    {
        internal static Identity Of(MapPreparedResource resource) => new(resource.Reference.Key, resource.PayloadDigest,
            resource.Payload is MapRigidResource && resource.Reference.Key.Kind == MapRenderKind.Foliage ? default : resource.Bounds);
    }
    sealed record Owner(Identity Identity, MapRenderHandle Handle);
    sealed class Batch(MapRenderPlan[] plans, IDisposable source) : IDisposable
    {
        internal MapRenderPlan[] Plans => plans;
        public void Dispose() { foreach (var plan in plans) plan.Dispose(); source.Dispose(); }
    }
    sealed class Pending(MapRenderSourceState state, long epoch, int areas)
    {
        internal MapRenderSourceState State => state;
        internal long Epoch => epoch;
        internal MapRenderBuildProgress Progress { get; } = new(epoch, areas);
        internal MapRenderBuildQueue.Job? Job;
        internal SourceRetention? SourceCharge;
        internal Batch? Batch;
        internal readonly Dictionary<Identity, MapPreparedResource> Resources = new();
        internal readonly Dictionary<Identity, Owner> Owners = new();
        internal readonly Dictionary<Identity, MapRenderAdmittedUpload> Uploads = new();
        internal readonly List<Owner> Created = [];
        internal MapRenderUploadPreflight? UploadAdmission;
        internal bool PublishNext, UploadsAdmitted;
    }
    sealed class CompositeSink : IMapDrawSink
    {
        internal (object Identity, int Capacity)[] StorageForTests =>
            [(KhaozEngine.Render3D.TestObservationIdentity.For(_canonical), _canonical.EnsureCapacity(0)),
                (KhaozEngine.Render3D.TestObservationIdentity.For(_drawn), _drawn.EnsureCapacity(0)),
                (KhaozEngine.Render3D.TestObservationIdentity.For(_aliases), _aliases.EnsureCapacity(0))];
        IMapDrawSink _sink = null!;
        Dictionary<MapResourceReference, Owner> _owners = null!;
        internal void Prepare(int count)
        {
            var canonical = new Dictionary<Identity, MapResourceReference>(count);
            var drawn = new HashSet<MapResourceReference>(count);
            var aliases = new Dictionary<MapResourceReference, MapResourceReference>(count);
            _canonical = canonical; _drawn = drawn; _aliases = aliases;
            _sink = null!; _owners = null!;
        }
        internal void Clear() => Prepare(0);
        internal void Reset(IMapDrawSink sink, Dictionary<MapResourceReference, Owner> owners)
        { _sink = sink; _owners = owners; _canonical.Clear(); _drawn.Clear(); _aliases.Clear(); }
        Dictionary<Identity, MapResourceReference> _canonical = new();
        HashSet<MapResourceReference> _drawn = new();
        Dictionary<MapResourceReference, MapResourceReference> _aliases = new();
        public void Register(MapPreparedResource resource)
            => Register(resource, resource.Reference, null);
        internal void Register(MapRenderPlan plan)
        {
            var resources = plan.PayloadResources;
            for (int i = 0; i < resources.Count; i++)
            {
                var resource = resources[i];
                Register(resource, plan.BoundReference(resource.Reference), plan);
            }
        }
        void Register(MapPreparedResource resource, MapResourceReference bound, MapRenderPlan? plan)
        {
            if (_aliases.ContainsKey(bound)) return;
            if (!_owners.TryGetValue(bound, out var owner)) throw new InvalidOperationException("Only accepted resources can be recorded.");
            if (!_canonical.TryGetValue(owner.Identity, out var reference))
            { reference = bound; _canonical.Add(owner.Identity, reference); }
            if (_sink is MapScene3DSink native) native.RegisterReference(bound);
            else
            {
                resource = plan?.BindResource(resource) ?? resource;
                _sink.Register(resource.Payload is MapFoliageResource foliage ? resource with { Payload = foliage.Detached() } : resource);
            }
            _aliases.Add(bound, reference);
        }
        public void Write(in MapDrawRecord draw)
        {
            var reference = _aliases[draw.Resource];
            if (_drawn.Add(reference)) _sink.Write(draw with { Resource = reference });
        }
    }
}
