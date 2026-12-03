using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics;

using BepuStaticHandle = BepuPhysics.StaticHandle;
using SeamStaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Physics.Bepu;

internal sealed class SupportNeighborhoodCollector : SupportNeighborhoodProof
{
    readonly CapsuleFeatureCaptureScratch _capture = new();
    readonly List<CapsuleFeaturePolyhedron> _leaves = [];
    readonly List<int> _triangles = [];
    readonly List<CollidableReference> _found = [];
    readonly List<(SeamStaticHandle Seam, BepuStaticHandle Installed)> _candidates = [];
    readonly HashSet<int> _seen = [];

    internal new void Begin(CapsuleShape probe, Pose pose, float bandMetres)
    {
        _capture.Reset();
        base.Begin(probe, pose, bandMetres);
    }

    /// <summary>The selected statics whose broadphase bounds reach the probe inflated by the band, in seam handle
    /// order. Dynamic bodies and statics the view excludes are never candidates. The list is reused by the next
    /// query.</summary>
    internal List<(SeamStaticHandle Seam, BepuStaticHandle Installed)> Candidates(Simulation simulation,
        IReadOnlyDictionary<int, int> reverseHandles, StaticQueryExclusions? exclusions, CapsuleShape probe,
        Pose pose, float bandMetres)
    {
        SupportQueryDiagnostics.Record(SupportQueryCounter.Volumes);
        PhysicsAabb bounds = CandidateBounds(probe, pose, bandMetres);
        _found.Clear();
        _candidates.Clear();
        _seen.Clear();
        var collector = new OverlapCollector(_found);
        simulation.BroadPhase.GetOverlaps(bounds.Lower, bounds.Upper, ref collector);
        foreach (CollidableReference collidable in _found)
        {
            if (collidable.Mobility != CollidableMobility.Static) continue;
            if (exclusions is not null && !exclusions.Allows(collidable)) continue;
            if (!reverseHandles.TryGetValue(collidable.StaticHandle.Value, out int seam) || !_seen.Add(seam)) continue;
            _candidates.Add((new SeamStaticHandle(seam), collidable.StaticHandle));
        }
        SupportQueryDiagnostics.Record(SupportQueryCounter.SelectedStatics, _candidates.Count);
        _candidates.Sort(static (a, b) => a.Seam.Value.CompareTo(b.Seam.Value));
        return _candidates;
    }

    /// <summary>Considers every element of one selected static: the faces of its box and hull leaves and the tangent
    /// elements of its sphere, capsule and cylinder leaves, or the triangles of its mesh near the probe. A capture
    /// refusal is the neighborhood's status, and failed bounded arithmetic in a kernel is Unsupported.</summary>
    internal CapsuleFeatureStatus Collect(Simulation simulation, SeamStaticHandle seam,
        in StaticDescription description, BepuAuthoredFeatures? authored = null)
    {
        Polygons.Clear();
        Curves.Clear();
        CapsuleFeatureStatus captured;
        if (SupportNeighborhoodMesh.IsMesh(description.Shape))
        {
            captured = SupportNeighborhoodMesh.Polygons(simulation, description.Shape, description.Pose, seam, Start,
                End, Low, High, Reach, _triangles, PolygonPool, Polygons);
            if (captured != CapsuleFeatureStatus.Complete) return captured;
        }
        else
        {
            captured = SupportNeighborhoodPolyhedra.Capture(simulation, description.Shape, description.Pose, _capture,
                _leaves);
            if (captured != CapsuleFeatureStatus.Complete) return captured;
            foreach (CapsuleFeaturePolyhedron leaf in _leaves)
            {
                authored?.Attach(simulation, description.Shape, leaf);
                SupportPolygons.Polygons(seam, leaf, PolygonPool, Polygons);
            }
            captured = SupportNeighborhoodCurved.Capture(simulation, description.Shape, description.Pose, Curves);
            if (captured != CapsuleFeatureStatus.Complete) return captured;
        }
        return CollectSource(seam);
    }
}
