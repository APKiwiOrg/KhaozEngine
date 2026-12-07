using System;
using System.Numerics;

namespace KhaozEngine.Physics;

/// <summary>An exact represented coordinate, not an interval midpoint.</summary>
public readonly record struct PhysicsEvidencePoint(double X, double Y, double Z);
public enum PhysicsEvidenceKind : byte { Triangle, SolidPolygon, Sphere, Capsule, Cylinder }
public enum PhysicsEvidenceStatus : byte { Unavailable, Complete, Unsupported, Unresolved, CapacityExceeded }

/// <summary>Callback-local installed address and actual geometry. Primitive poses use the physics frame.
/// Neither a local static handle nor this callback's spans are portable evidence identity.</summary>
public readonly record struct PhysicsEvidenceFace(StaticHandle Static, int Leaf, int Feature,
    PhysicsEvidenceKind Kind, Pose Pose, float Radius, float HalfLength)
{
    /// <summary>The audited authored-to-represented drift in the current physics frame, in metres.</summary>
    public float AuthoredDriftMetres { get; init; }
}
public delegate bool PhysicsEvidenceVisitor(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices);

/// <summary>Captures complete selected static geometry in an authenticated read interval, including possible authored boundary touches.</summary>
public interface IPhysicsStaticEvidence
{
    /// <summary>True for a provider that can report non-zero authored drift or repack installed geometry. False by default.</summary>
    bool MayDriftFromAuthored => false;

    PhysicsEvidenceStatus CaptureStaticEvidence(IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum,
        int maximumFeatures, PhysicsEvidenceVisitor visitor);
}
