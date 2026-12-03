using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;
using BepuStaticHandle = BepuPhysics.StaticHandle;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Physics.Bepu;

internal sealed class SupportFootprintCollector : SupportFootprintProof
{
    readonly CapsuleFeatureCaptureScratch _capture = new();
    readonly List<CapsuleFeaturePolyhedron> _leaves = [];
    readonly List<int> _triangles = [];
    readonly List<CollidableReference> _found = [];
    readonly List<(StaticHandle Seam, BepuStaticHandle Installed)> _candidates = [];
    readonly HashSet<int> _seen = [];

    public SupportFootprintCollector() { }

    internal SupportFootprintCollector(int curvedWorkLimit) : base(curvedWorkLimit) { }

    internal new bool Begin(in SupportFootprintRequest request)
    {
        _capture.Reset();
        return base.Begin(request);
    }

    internal List<(StaticHandle Seam, BepuStaticHandle Installed)> Candidates(Simulation simulation,
        IReadOnlyDictionary<int, int> reverse, StaticQueryExclusions? exclusions)
    {
        SupportQueryDiagnostics.Record(SupportQueryCounter.Volumes);
        _found.Clear();
        _candidates.Clear();
        _seen.Clear();
        var overlaps = new OverlapCollector(_found);
        simulation.BroadPhase.GetOverlaps(Bounds.Minimum, Bounds.Maximum, ref overlaps);
        foreach (CollidableReference item in _found)
        {
            if (item.Mobility != CollidableMobility.Static || (exclusions is not null && !exclusions.Allows(item)) ||
                !reverse.TryGetValue(item.StaticHandle.Value, out int id) || !_seen.Add(id)) continue;
            _candidates.Add((new StaticHandle(id), item.StaticHandle));
        }
        _candidates.Sort(static (a, b) => a.Seam.Value.CompareTo(b.Seam.Value));
        SupportQueryDiagnostics.Record(SupportQueryCounter.SelectedStatics, _candidates.Count);
        return _candidates;
    }

    internal CapsuleFeatureStatus Collect(Simulation simulation, StaticHandle owner, in StaticDescription description,
        InstalledSupportGeometryCache installed, long staticGeometryVersion, BepuAuthoredFeatures? authored = null)
    {
        if (WorkFailed) return CapsuleFeatureStatus.Unsupported;
        Polygons.Clear();
        Curves.Clear();
        CapsuleFeatureStatus captured;
        using (ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportCapture))
        {
            if (SupportNeighborhoodMesh.IsMesh(description.Shape))
                captured = SupportNeighborhoodMesh.Polygons(simulation, description.Shape, description.Pose, owner,
                    Bounds, _triangles, PolygonPool, Polygons, installed.MeshWorldForms, staticGeometryVersion);
            else
            {
                captured = installed.GetOrCapture(simulation, owner, description.Shape, staticGeometryVersion, out var geometry);
                if (captured == CapsuleFeatureStatus.Complete) captured = Installed(simulation, owner, description, geometry!);
                else
                {
                    // A local capture failure must keep the full evaluator's original refusal ordering. The cache
                    // retains no refusal, so readers never write invalidations.
                    captured = SupportNeighborhoodPolyhedra.Capture(simulation, description.Shape, description.Pose,
                        Bounds, _capture, _leaves, Curves);
                    if (captured == CapsuleFeatureStatus.Complete) DerivePolygons(owner);
                }
            }
        }
        if (captured != CapsuleFeatureStatus.Complete) return captured;
        if (authored is not null)
            foreach (var polygon in Polygons)
                polygon.AuthoredElementId = authored.Face(simulation, description.Shape, polygon.ElementId);
        return CollectSource(owner);
    }

    // Binds the published world form when its pose bits match the live description. Otherwise materializes as the
    // reference does, and a reader that finds no published form also snapshots and publishes the result.
    CapsuleFeatureStatus Installed(Simulation simulation, StaticHandle owner, in StaticDescription description,
        InstalledSupportGeometry geometry)
    {
        if (SupportReferenceEvaluation.Active) return Materialize(simulation, owner, description, geometry);
        InstalledSupportWorldForm? form = geometry.WorldForm;
        if (form is null)
        {
            if (ContactAllocationDiagnostics.Observed) return BuildWorldForm(simulation, owner, description, geometry);
            lock (geometry.WorldFormGate)
            {
                form = geometry.WorldForm;
                if (form is null) return BuildWorldForm(simulation, owner, description, geometry);
            }
        }
        if (!form.Matches(simulation, description)) return Materialize(simulation, owner, description, geometry);
        using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportMaterialization);
        form.Bind(owner, PolygonPool, Polygons, Curves);
        return CapsuleFeatureStatus.Complete;
    }

    // A refused materialization publishes nothing, so a later reader builds again. The building query joins with the
    // topology it just certified, as a binding query would. The certification is form work, counted by
    // WorldFormBuilds alone, so its arithmetic stays out of the query counters.
    CapsuleFeatureStatus BuildWorldForm(Simulation simulation, StaticHandle owner, in StaticDescription description,
        InstalledSupportGeometry geometry)
    {
        CapsuleFeatureStatus status = Materialize(simulation, owner, description, geometry);
        if (status != CapsuleFeatureStatus.Complete) return status;
        using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportMaterialization);
        SupportQueryDiagnostics.Record(SupportQueryCounter.WorldFormBuilds);
        InstalledSupportWorldForm form;
        SupportQueryDiagnostics.ThreadState counting = SupportQueryDiagnostics.Exchange(
            SupportQueryDiagnostics.ThreadState.Fresh(false));
        try { form = new InstalledSupportWorldForm(simulation, description, _leaves, Polygons, Curves, Kernel); }
        finally { SupportQueryDiagnostics.Exchange(counting); }
        form.AttachTopology(Polygons);
        geometry.Publish(form);
        return status;
    }

    // The reference materialization and polygon derivation, into this collector's scratch.
    CapsuleFeatureStatus Materialize(Simulation simulation, StaticHandle owner, in StaticDescription description,
        InstalledSupportGeometry geometry)
    {
        CapsuleFeatureStatus status;
        using (ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportMaterialization))
            status = geometry.Materialize(simulation, description, _capture, _leaves, Curves);
        if (status != CapsuleFeatureStatus.Complete)
            return status == CapsuleFeatureStatus.Ambiguous ? status : CapsuleFeatureStatus.Unsupported;
        DerivePolygons(owner);
        return status;
    }

    void DerivePolygons(StaticHandle owner)
    {
        using var phase = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.SupportMaterialization);
        foreach (CapsuleFeaturePolyhedron leaf in _leaves)
            SupportPolygons.Polygons(owner, leaf, PolygonPool, Polygons, footprint: true);
    }
}
