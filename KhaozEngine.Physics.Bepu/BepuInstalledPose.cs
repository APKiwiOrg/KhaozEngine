using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuUtilities;

namespace KhaozEngine.Physics.Bepu;

internal static class BepuInstalledPose
{
    // Test observation of legacy dual admissions on this thread. Support queries must leave it unchanged.
    [ThreadStatic] static StrongBox<int>? t_dualAdmissions;

    internal static StrongBox<int>? ObserveDualAdmissions(StrongBox<int>? probe)
    {
        StrongBox<int>? prior = t_dualAdmissions;
        t_dualAdmissions = probe;
        return prior;
    }

    internal static bool TryCreate(in RigidPose pose, out InstalledPoseOperator result)
    {
        if (t_dualAdmissions is { } probe) probe.Value++;
        result = default;
        if (!InstalledPoseOperator.Within(pose.Position, RepresentedGeometryTransforms.MaximumPositionMagnitude) ||
            !RepresentedGeometryTransforms.QuaternionNormWithinBand(pose.Orientation)) return false;
        Quaternion q = pose.Orientation;
        InstalledPoseOperator.RealCoefficients(q, out FeaturePoint realX, out FeaturePoint realY, out FeaturePoint realZ);
        RepresentedGeometryTransforms.QuaternionCoefficients(q, out GeometryVector graphX,
            out GeometryVector graphY, out GeometryVector graphZ);
        CaptureCoefficients(q, out Matrix3x3 scalar, out Matrix3x3Wide wide);
        FeaturePoint x = Certify(realX, graphX, scalar.X, wide.X, out FeaturePoint representedX);
        FeaturePoint y = Certify(realY, graphY, scalar.Y, wide.Y, out FeaturePoint representedY);
        FeaturePoint z = Certify(realZ, graphZ, scalar.Z, wide.Z, out FeaturePoint representedZ);
        if (!x.IsResolved || !y.IsResolved || !z.IsResolved) return false;
        result = new(x, y, z, pose.Position, representedX, representedY, representedZ);
        return result.IsResolved;
    }

    internal static bool TryCreateSupport(in RigidPose pose, out InstalledPoseOperator result)
    {
        result = default;
        if (!InstalledPoseOperator.Within(pose.Position, RepresentedGeometryTransforms.MaximumPositionMagnitude) ||
            !RepresentedGeometryTransforms.QuaternionNormWithinBand(pose.Orientation)) return false;
        CaptureCoefficients(pose.Orientation, out Matrix3x3 scalar, out Matrix3x3Wide wide);
        if (!Matches(scalar.X, wide.X) || !Matches(scalar.Y, wide.Y) || !Matches(scalar.Z, wide.Z)) return false;
        FeaturePoint x = FeaturePoint.Exact(scalar.X), y = FeaturePoint.Exact(scalar.Y), z = FeaturePoint.Exact(scalar.Z);
        result = new(x, y, z, pose.Position, x, y, z);
        return result.IsResolved && InstalledSweepBounds.OperationalCoefficientsMatch(result, pose.Orientation);
    }

    // Both doors read the same pinned scalar and broadcast SIMD implementations. Support requires every
    // coefficient bit to match, retaining the scalar's signed zeros as exact dyadic source inputs.
    static void CaptureCoefficients(Quaternion q, out Matrix3x3 scalar, out Matrix3x3Wide wide)
    {
        Matrix3x3.CreateFromQuaternion(q, out scalar);
        var wideQ = new QuaternionWide
        {
            X = new Vector<float>(q.X),
            Y = new Vector<float>(q.Y),
            Z = new Vector<float>(q.Z),
            W = new Vector<float>(q.W),
        };
        Matrix3x3Wide.CreateFromQuaternion(wideQ, out wide);
    }

    static bool Matches(Vector3 scalar, Vector3Wide wide) => Matches(scalar.X, wide.X) &&
        Matches(scalar.Y, wide.Y) && Matches(scalar.Z, wide.Z);

    static bool Matches(float scalar, Vector<float> wide)
    {
        if (!float.IsFinite(scalar)) return false;
        int bits = BitConverter.SingleToInt32Bits(scalar);
        for (int i = 0; i < Vector<float>.Count; i++)
            if (BitConverter.SingleToInt32Bits(wide[i]) != bits) return false;
        return true;
    }

    static FeaturePoint Certify(FeaturePoint real, GeometryVector graph, Vector3 scalar, Vector3Wide wide,
        out FeaturePoint represented)
    {
        FeatureNumber x = Certify(real.X, graph.X, scalar.X, wide.X, out FeatureNumber rx);
        FeatureNumber y = Certify(real.Y, graph.Y, scalar.Y, wide.Y, out FeatureNumber ry);
        FeatureNumber z = Certify(real.Z, graph.Z, scalar.Z, wide.Z, out FeatureNumber rz);
        represented = new(rx, ry, rz);
        return new(x, y, z);
    }

    static FeatureNumber Certify(FeatureNumber real, GeometryInterval graph, float scalar, Vector<float> wide,
        out FeatureNumber represented)
    {
        represented = default;
        if (!real.IsResolved || !graph.IsResolved || !InstalledPoseOperator.Contains(graph, scalar)) return default;
        double low = scalar, high = scalar;
        for (int i = 0; i < Vector<float>.Count; i++)
        {
            if (!InstalledPoseOperator.Contains(graph, wide[i])) return default;
            low = Math.Min(low, wide[i]); high = Math.Max(high, wide[i]);
        }
        represented = low == high ? FeatureNumber.Exact(low) : FeatureNumber.Enclosed(GeometryInterval.Enclose(low, high));
        // This strengthening requires the independently evaluated real polynomial AND every
        // actual represented source conversion to agree. No coefficient midpoint enters it.
        if (real.IsExact && low == real.Value && high == real.Value) return real;
        return FeatureNumber.Enclosed(GeometryInterval.Enclose(Math.Min(real.Bounds.Lower, low),
            Math.Max(real.Bounds.Upper, high)));
    }
}
