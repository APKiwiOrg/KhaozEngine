using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal sealed class PhysicsSweepEligibility
{
    private readonly LeafSelection _unproved = new();
    private readonly LeafSelection _general = new();
    private readonly LeafSelection _outsideStoredDomain = new();
    private bool _ready;

    internal void Prepare(ReadOnlySpan<AdmittedColliderLeaf> leaves)
    {
        if (_ready) return;
        foreach (ref readonly var leaf in leaves)
        {
            if (OutsideStoredDomain(leaf)) _outsideStoredDomain.Add(leaf);
            if (leaf.ErrorMetres != 0 && (leaf.SweepError is null || leaf.Represented is SnapshotMeshShape))
            {
                _unproved.Add(leaf);
                continue;
            }
            if (PhysicsProofQueries.IdentityBox(leaf)) continue;
            if (leaf.Represented is SnapshotHullShape { FaceCount: 0 } || !PhysicsLeafGeometry.TryMap(leaf, out _))
                _unproved.Add(leaf);
            else
                _general.Add(leaf);
        }
        _ready = true;
    }

    internal void Invalidate()
    {
        _ready = false;
        _unproved.Clear();
        _general.Clear();
        _outsideStoredDomain.Clear();
    }

    internal bool AdmitsStoredDomain(in PhysicsSelection selection, ref CapsuleSweepWork work) =>
        _ready && !_outsideStoredDomain.HasSelected(selection, ref work);

    internal bool AdmitsSweep(in PhysicsSelection selection, in CapsuleQueryDimensions capsule,
        Vector3 centre, Vector3 displacement, ref CapsuleSweepWork work) =>
        _ready && !_unproved.HasSelected(selection, ref work) &&
        (_general.IsEmpty || CapsuleGeneralSweepPolicy.ContainsQuery(centre, capsule.Radius, capsule.Length * 0.5f, displacement) ||
            !_general.HasSelected(selection, ref work));

    private static bool OutsideStoredDomain(in AdmittedColliderLeaf leaf)
    {
        const float limit = CapsuleGeneralSweepPolicy.MaximumStoredCoordinate;
        if (leaf.Basis is null && leaf.Represented is BoxShape box)
        {
            Vector3 p = leaf.Pose.Position, h = box.HalfExtents;
            return Math.Abs((double)p.X) + h.X > limit || Math.Abs((double)p.Y) + h.Y > limit || Math.Abs((double)p.Z) + h.Z > limit;
        }
        return !InstalledPoseOperator.Within(leaf.Bounds.Lower, limit) ||
            !InstalledPoseOperator.Within(leaf.Bounds.Upper, limit);
    }

    private sealed class LeafSelection
    {
        private readonly HashSet<int> _statics = [];
        private bool _hasDynamic;

        internal bool IsEmpty => !_hasDynamic && _statics.Count == 0;

        internal void Add(in AdmittedColliderLeaf leaf)
        {
            if (leaf.Dynamic) _hasDynamic = true;
            else _statics.Add(leaf.LogicalBodyId);
        }

        internal void Clear()
        {
            _statics.Clear();
            _hasDynamic = false;
        }

        internal bool HasSelected(in PhysicsSelection selection, ref CapsuleSweepWork work)
        {
            if (_hasDynamic && selection.AllowsDynamics) return true;
            if (_statics.Count == 0 || selection.Filter.Mobility == QueryMobility.Dynamics) return false;
            if (selection.StaticTarget is int target)
            {
                work.AdmissionVisits++;
                return _statics.Contains(target) && selection.AllowsStatic(target);
            }
            if (_statics.Count > selection.StaticExclusionCount) return true;
            foreach (int id in _statics)
            {
                work.AdmissionVisits++;
                if (selection.AllowsStatic(id)) return true;
            }
            return false;
        }
    }
}
