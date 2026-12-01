using System;
using System.Numerics;
using BepuPhysics;
using BepuUtilities;

namespace KhaozEngine.Physics.Bepu;

using static KhaozEngine.Physics.Geometry.InstalledPoseOperations;

/// <summary>Operation correspondence only. Each primitive encloses its real expression and
/// binary32 evaluation. These non-affine rounded point boxes never establish finite topology.</summary>
internal static class BepuPoseComposition
{
    internal static bool ProveComposition(in RigidPose child, in RigidPose root, in RigidPose world)
    {
        if (!BepuInstalledPose.TryCreate(root, out InstalledPoseOperator rootOperator) ||
            !BepuInstalledPose.TryCreate(child, out _) || !BepuInstalledPose.TryCreate(world, out _)) return false;
        return ProveComposition(child, root, world, rootOperator);
    }

    internal static bool ProveSupportComposition(in RigidPose child, in RigidPose root, in RigidPose world)
    {
        if (!BepuInstalledPose.TryCreateSupport(root, out InstalledPoseOperator rootOperator) ||
            !BepuInstalledPose.TryCreateSupport(child, out _) || !BepuInstalledPose.TryCreateSupport(world, out _)) return false;
        return ProveComposition(child, root, world, rootOperator);
    }

    static bool ProveComposition(in RigidPose child, in RigidPose root, in RigidPose world,
        in InstalledPoseOperator rootOperator)
    {
        Quaternion a = child.Orientation, b = root.Orientation;
        GeometryInterval ax = GeometryInterval.Exact(a.X), ay = GeometryInterval.Exact(a.Y);
        GeometryInterval az = GeometryInterval.Exact(a.Z), aw = GeometryInterval.Exact(a.W);
        GeometryInterval bx = GeometryInterval.Exact(b.X), by = GeometryInterval.Exact(b.Y);
        GeometryInterval bz = GeometryInterval.Exact(b.Z), bw = GeometryInterval.Exact(b.W);
        // QuaternionEx.cs:49-52 and QuaternionWide.cs:468-471, in their actual source order.
        GeometryInterval x = Subtract(Add(Add(Multiply(aw, bx), Multiply(ax, bw)), Multiply(az, by)), Multiply(ay, bz));
        GeometryInterval y = Subtract(Add(Add(Multiply(aw, by), Multiply(ay, bw)), Multiply(ax, bz)), Multiply(az, bx));
        GeometryInterval z = Subtract(Add(Add(Multiply(aw, bz), Multiply(az, bw)), Multiply(ay, bx)), Multiply(ax, by));
        GeometryInterval w = Subtract(Subtract(Subtract(Multiply(aw, bw), Multiply(ax, bx)), Multiply(ay, by)), Multiply(az, bz));
        if (!InstalledPoseOperator.Contains(x, world.Orientation.X) || !InstalledPoseOperator.Contains(y, world.Orientation.Y) ||
            !InstalledPoseOperator.Contains(z, world.Orientation.Z) || !InstalledPoseOperator.Contains(w, world.Orientation.W)) return false;
        // Child offsets have their own finite 2048 m input bound. Vertex admission is not a
        // proof of an offset. QuaternionEx's doubled-factor placements are equivalent here:
        // doubling any admitted binary32 component is exact, finite, and multiplication commutes.
        GeometryVector position = Add(rootOperator.RoundedDirection(FeaturePoint.Exact(child.Position).Bounds),
            FeaturePoint.Exact(root.Position).Bounds);
        if (!Contains(position, world.Position)) return false;
        var wideA = Broadcast(a); var wideB = Broadcast(b);
        QuaternionWide.ConcatenateWithoutOverlap(wideA, wideB, out QuaternionWide wideOrientation);
        Vector3Wide.Broadcast(child.Position, out Vector3Wide offset);
        QuaternionWide.TransformWithoutOverlap(offset, wideB, out Vector3Wide rotated);
        Vector3Wide.Broadcast(root.Position, out Vector3Wide translation);
        Vector3Wide.Add(rotated, translation, out Vector3Wide widePosition);
        for (int i = 0; i < Vector<float>.Count; i++)
        {
            // The captured GetWorldPose result is the data. A differing represented continuation
            // would require another leaf operator, so this bounded slice conservatively refuses it.
            if (wideOrientation.X[i] != world.Orientation.X || wideOrientation.Y[i] != world.Orientation.Y ||
                wideOrientation.Z[i] != world.Orientation.Z || wideOrientation.W[i] != world.Orientation.W ||
                widePosition.X[i] != world.Position.X || widePosition.Y[i] != world.Position.Y ||
                widePosition.Z[i] != world.Position.Z) return false;
        }
        return true;
    }

    static QuaternionWide Broadcast(Quaternion value) => new()
    {
        X = new Vector<float>(value.X),
        Y = new Vector<float>(value.Y),
        Z = new Vector<float>(value.Z),
        W = new Vector<float>(value.W),
    };
}
