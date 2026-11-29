using System;
using System.Numerics;
using BepuPhysics;
using BepuUtilities;

namespace KhaozEngine.Physics.Bepu;

internal static class BepuSweepSource
{
    internal static bool TryCreate(in InstalledSweepLeaf leaf, Vector3 centre, Vector3 delta,
        float fraction, out CapsuleSweepSourceSample sample)
    {
        sample = default;
        if (!leaf.Map.IsExactlyRigid || !Permutation(leaf.Map.X, leaf.Map.RepresentedX) ||
            !Permutation(leaf.Map.Y, leaf.Map.RepresentedY) || !Permutation(leaf.Map.Z, leaf.Map.RepresentedZ) ||
            !float.IsFinite(fraction) || fraction < 0 || fraction > 1) return false;
        Pose root = leaf.ParentPose;
        Vector3Wide.Broadcast(root.Position, out var position);
        Vector3Wide.Broadcast(centre, out var query);
        Vector3Wide.Subtract(position, query, out var offset);
        Vector3Wide.Broadcast(-delta, out var velocity);
        Vector3Wide.Scale(velocity, new Vector<float>(fraction), out var movement);
        Vector3Wide.Add(offset, movement, out offset);
        Vector3Wide.Broadcast(leaf.LocalPose.Position, out var child);
        QuaternionWide.TransformWithoutOverlap(child, Broadcast(root.Orientation), out var rotated);
        Vector3Wide.Add(offset, rotated, out offset);
        // ConvexSweepTaskCommon.ConstructSamples adds the child after the root-relative
        // path. Transform its actual result, rather than subtracting the composed pose.
        QuaternionWide.Conjugate(Broadcast(leaf.Pose.Orientation), out var conjugate);
        Vector3Wide.Negate(offset, out var relative);
        QuaternionWide.TransformWithoutOverlap(relative, conjugate, out var local);
        Vector3Wide.Broadcast(Vector3.UnitY, out var axis);
        QuaternionWide.TransformWithoutOverlap(axis, conjugate, out var localAxis);
        Vector3 c = new(local.X[0], local.Y[0], local.Z[0]), a = new(localAxis.X[0], localAxis.Y[0], localAxis.Z[0]);
        if (!InstalledPoseOperator.Within(c, CapsuleGeneralSweepPolicy.MaximumStoredCoordinate) ||
            a != new Vector3((float)leaf.Map.RepresentedX.Y.Value, (float)leaf.Map.RepresentedY.Y.Value, (float)leaf.Map.RepresentedZ.Y.Value)) return false;
        for (int i = 1; i < Vector<float>.Count; i++)
            if (local.X[i] != c.X || local.Y[i] != c.Y || local.Z[i] != c.Z ||
                localAxis.X[i] != a.X || localAxis.Y[i] != a.Y || localAxis.Z[i] != a.Z) return false;
        sample = new(c, a);
        return true;
    }

    static bool Permutation(FeaturePoint real, FeaturePoint represented) => real.IsExact && represented.IsExact &&
        real.X.Value == represented.X.Value && real.Y.Value == represented.Y.Value && real.Z.Value == represented.Z.Value &&
        Component(real.X.Value) && Component(real.Y.Value) && Component(real.Z.Value);
    static bool Component(double value) => value is -1 or 0 or 1;
    static QuaternionWide Broadcast(Quaternion q) => new() { X = new(q.X), Y = new(q.Y), Z = new(q.Z), W = new(q.W) };
}
