using System;
using KhaozEngine.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;

namespace KhaozEngine.MapDoc.Interiors;

/// <summary>A complete prepared roof buffer or a typed refusal, with no partial buffer.</summary>
public sealed record MapRoofEvaluationBufferResult(MapSceneStatus Status, MapRoofEvaluationBuffer? Buffer, string? Detail)
{
    public MapSceneCapacity? Capacity { get; init; }
    public MapRoofPreparationCounts? Counts { get; init; }
    /// <summary>The counted refusal when preparation exceeds a room work budget.</summary>
    public MapDocumentFinding? Finding { get; init; }
}

/// <summary>Prepared scoped membership and reusable roof intent. Roofs is a live read-only view.</summary>
public sealed class MapRoofEvaluationBuffer
{
    internal MapPreparationReservation? PreparationOwnership { get; private set; }
    public long RetainedBytes { get; }
    public MapRoofPreparationCounts Counts { get; private set; } = null!;
    readonly MapScopedScene _scene;
    readonly MapSpaceMembership _membership;
    readonly MapSpaceMembershipScratch _scratch;
    internal object BoundRowsIdentityForTests => _scratch.BoundRowsIdentityForTests;
    readonly MapRoofIntentRows _intent;
    MapMembershipObservation _observation;

    MapRoofEvaluationBuffer(MapScopedScene scene, MapMembershipPreparation demand, long sceneInventoryBytes, MapMembershipDemandPlan? plan)
    {
        _scene = scene;
        _membership = new(scene.SurfaceView);
        _scratch = new(scene.SurfaceView, demand, plan);
        _intent = new(scene.CapturedBuildingIntent);
        _observation = new(MapMembershipStatus.Outside, null, default, scene.SurfaceView.ReadWitness);
        RetainedBytes = checked(128L + _scratch.InventoryBytes + _intent.InventoryBytes + sceneInventoryBytes);
    }
    /// <summary>Admits the complete scoped membership product against a fresh allowance from the scene's limits.
    /// Capacity, precision and input refusals carry no partial buffer. The returned Roofs view is reused by Evaluate.</summary>
    public static MapRoofEvaluationBufferResult Prepare(MapScopedScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var status = MapMembershipPreparation.Measure(scene, out var demand, out string? detail);
        if (status != MapSceneStatus.CompleteForScope) return new(status, null, detail);
        var limits = scene.Source.Data.Limits;
        if (!CapacityDemandDiagnostics.Check(scene, "MapRoofEvaluationBuffer.Bytes", "MaxPreparedBytes", 0, demand.Bytes, limits.MaxPreparedBytes, demand.Bytes > limits.MaxPreparedBytes, CapacityDemandLifetime.Transient, allowanceSource: limits) &&
            !CapacityDemandDiagnostics.Check(scene, "MapRoofEvaluationBuffer.Faces", "MaxPreparedFaces", 0, demand.Faces, limits.MaxPreparedFaces, demand.Faces > limits.MaxPreparedFaces, CapacityDemandLifetime.Inventory, allowanceSource: limits))
        {
            status = MapMembershipPreflight.Check(scene, demand);
            if (status != MapSceneStatus.CompleteForScope) return Refused(status);
        }
        return PrepareAdmitted(scene, new MapSceneAdmission(limits), demand);
    }
    internal static MapRoofEvaluationBufferResult Prepare(MapScopedScene scene, MapSceneAdmission admission, bool requireCompletePolicy = false)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(admission);
        var status = MapMembershipPreparation.Measure(scene, out var demand, out string? detail);
        if (status != MapSceneStatus.CompleteForScope) return new(status, null, detail);
        if (admission.CanReservePreparation(demand.Bytes, demand.Faces))
        {
            status = MapMembershipPreflight.Check(scene, demand);
            if (status != MapSceneStatus.CompleteForScope) return Refused(status);
        }
        return PrepareAdmitted(scene, admission, demand, requireCompletePolicy);
    }
    static MapRoofEvaluationBufferResult PrepareAdmitted(MapScopedScene scene, MapSceneAdmission admission, MapMembershipPreparation demand, bool requireCompletePolicy = false)
    {
        var counts = new MapRoofPreparationCounts { HeaderBytes = demand.Bytes };
        using var interval = new MapMembershipPreparationInterval(admission, counts);
        interval.Stage(counts.Header);
        if (admission.PreparationRefusal(demand.Bytes, demand.Faces) is { } headerCapacity) return Refused(headerCapacity, counts);
        using var active = admission.Enter();
        using var preparation = admission.BeginPreparation();
        using var build = new MapMembershipBuild(admission, preparation, counts, scene);
        try
        {
            preparation.Reserve(demand.Bytes);
            var sceneOwner = requireCompletePolicy ? scene.PreparationOwnership : null;
            using var dependency = sceneOwner is null ? null : preparation.WorkspaceOwner.Borrow(sceneOwner);
            long sceneInventoryBytes = sceneOwner?.Bytes ?? 0;
            if (requireCompletePolicy && demand.QueryRefusal is { } refusal)
                return Refused(new MapSceneCapacity(refusal.Budget!, refusal.ActualCount!.Value, refusal.Limit!.Value), counts)
                    with { Finding = refusal };
            if (demand.QueryRefusal is not null)
            {
                var limited = new MapRoofEvaluationBuffer(scene, demand, 0, null) { Counts = counts };
                counts.RetainedBytes = counts.PrivateCapacityBytes = limited.RetainedBytes;
                limited.PreparationOwnership = preparation.Complete(limited.RetainedBytes);
                return new(scene.Witness.WholeWorldComplete ? MapSceneStatus.WholeWorldComplete : MapSceneStatus.CompleteForScope,
                    limited, null) { Counts = counts };
            }
            if (requireCompletePolicy && demand.Prisms != 0)
            {
                interval.Stage(counts.Validation);
                // The dependency remains charged in this view throughout validation and membership.
                // A refusal releases only our borrowed attribution, preserving the original receipt.
                using var validation = new MapPrismValidationWorkspace(admission, counts, demand.Records);
                var errors = MapPrismCoverage.Validate(scene.SurfaceView, scene.Scope.Surfaces.Limits.Refinement ?? new(), null, throwOnValidationBudget: true);
                if (errors.Count != 0) return new(MapSceneStatus.Invalid, null, "Incomplete canonical roof policy. " + string.Join("\n", errors)) { Counts = counts };
            }
            interval.Stage(counts.Planner);
            using var planning = admission.Workspace();
            var records = MapSpaceGeometry.Records(scene.SurfaceView).ToArray();
            var plan = new MapMembershipDemandPlan(scene.SurfaceView, records, planning);
            if (!admission.TryReservePreparation(0, counts.SpanFaces + counts.ChartFaces, out var capacity)) return Refused(capacity!, counts);
            interval.Stage(counts.Publication);
            using var publication = admission.Workspace();
            publication.Reserve(checked(4096L + 64L * records.Length));
            interval.Stage(counts.Construction);
            var buffer = new MapRoofEvaluationBuffer(scene, demand, sceneInventoryBytes, plan) { Counts = counts };
            interval.Stage(counts.Publication);
            publication.Dispose();
            planning.Dispose();
            counts.RetainedBytes = buffer.RetainedBytes;
            counts.SharedCapacityBytes = buffer._scratch.SharedBytes;
            counts.PrivateCapacityBytes = checked(buffer.RetainedBytes - sceneInventoryBytes - counts.SharedCapacityBytes);
            if (counts.PrivateCapacityBytes > preparation.WorkspaceOwner.OwnedBytes ||
                counts.SharedCapacityBytes != preparation.WorkspaceOwner.SharedProductBytes())
                throw new InvalidOperationException("Membership inventory was not admitted before construction.");
            dependency?.Absorb();
            buffer.PreparationOwnership = preparation.Complete(buffer.RetainedBytes);
            return new(scene.Witness.WholeWorldComplete ? MapSceneStatus.WholeWorldComplete : MapSceneStatus.CompleteForScope, buffer, null) { Counts = counts };
        }
        catch (Exception error) when (error is MapExactOverflowException or OverflowException) { return Refused(MapSceneStatus.NotRepresentable, counts); }
        catch (MapSceneCapacityException error) { return Refused(error.Capacity, counts); }
        catch (MapDocumentException error) when (error is
            { Reason: MapDocumentRefusal.WorkCapacityExceeded, Budget: MapMembershipWorkLimit.CellTestsBudget or MapPrismFragmentWork.Budget or MapOccupiedClipWork.Budget or MapPrismPeerWork.Budget })
        {
            return Refused(new MapSceneCapacity(error.Budget!, error.ActualCount!.Value, error.Limit!.Value), counts)
                with { Finding = MapDocumentFinding.FromException(error) };
        }
    }
    static MapRoofEvaluationBufferResult Refused(MapSceneCapacity capacity, MapRoofPreparationCounts? counts = null) =>
        new(MapSceneStatus.CapacityExceeded, null, capacity.Message) { Capacity = capacity, Counts = counts };
    static MapRoofEvaluationBufferResult Refused(MapSceneStatus status, MapRoofPreparationCounts? counts = null) => new(status, null, status switch
    {
        MapSceneStatus.NotRepresentable => "Membership exact precision cannot be prepared.",
        MapSceneStatus.CapacityExceeded => "Membership preparation exceeds the scene allowance.",
        _ => "Invalid acquired membership geometry.",
    })
    { Counts = counts };
    public MapMembershipStatus Status => _observation.Status;
    public string? SpaceId => _observation.SpaceId;
    internal int ProducedPartsForTests => _scratch.ProducedPartsForTests;
    /// <summary>The counted room work refusal from the last observer question.</summary>
    public MapDocumentFinding? Finding => _observation.Finding;
    public IReadOnlyList<MapRoofIntent> Roofs => _intent.Roofs;

    public void Evaluate(MapFramePoint observer, MapRoofMode mode)
    {
        if (mode is not (MapRoofMode.Auto or MapRoofMode.AlwaysVisible or MapRoofMode.AlwaysHidden))
            throw new ArgumentOutOfRangeException(nameof(mode));
        _observation = _membership.Query(observer, _scratch);
        _intent.Evaluate(_observation, mode);
    }
    internal MapRoofIntentResult Detach() => new(Status, SpaceId, _intent.Detach(), _scene.SurfaceView.ReadWitness)
    { Finding = Finding };
}
