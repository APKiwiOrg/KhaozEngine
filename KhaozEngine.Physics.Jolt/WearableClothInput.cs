using System;
using System.Numerics;
using System.Collections.Immutable;

namespace KhaozEngine.Physics.Jolt;

internal readonly record struct WearableClothNode(Vector3 Rest, Vector3 Fitted, float InverseMass, float MaxDistance,
    float BackstopDistance, float BackstopRadius, ulong Source);
internal readonly record struct WearableClothTriangle(int A, int B, int C)
{
    internal bool Contains(int vertex) => A == vertex || B == vertex || C == vertex;
    internal bool Neighbors(WearableClothTriangle other) => Contains(other.A) || Contains(other.B) || Contains(other.C);
}
internal readonly record struct WearableClothEdge(int A, int B, float RestLength, float Compliance);
internal readonly record struct WearableClothBend(int A, int B, int OppositeA, int OppositeB, float RestAngle, float Compliance);
internal readonly record struct WearableClothDetail(int Vertex, int Face, Vector3 Weights, float SignedOffset);
internal readonly record struct WearableClothLayerPoint(int Lining, int Outer)
{
    internal Vector3 At(ReadOnlySpan<Vector3> positions) => .5f * (positions[Lining] + positions[Outer]);
    internal bool Valid(int count) => (uint)Lining < count && (uint)Outer < count;
}

internal readonly record struct WearableClothMaterialTriangle(WearableClothLayerPoint A, WearableClothLayerPoint B,
    WearableClothLayerPoint C, double Uu, double Uv, double Vv)
{
    internal bool Valid(int count) => A.Valid(count) && B.Valid(count) && C.Valid(count) &&
        Uu > 0 && Vv > 0 && double.IsFinite(Uu + Vv) && Uu * Vv > Uv * Uv;

    internal bool KeepsStrain(ReadOnlySpan<Vector3> positions)
    {
        const double maximum = 1.02 * 1.02;
        Vector3 a = A.At(positions);
        Vector3 u = B.At(positions) - a, v = C.At(positions) - a;
        double uu = maximum * Uu - Dot(u, u);
        double uv = maximum * Uv - Dot(u, v);
        double vv = maximum * Vv - Dot(v, v);
        return uu >= 0 && vv >= 0 && uu * vv >= uv * uv;
    }

    internal static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
}

internal readonly record struct WearableClothBind(ulong Source, WearableClothNode[] Nodes, WearableClothTriangle[] Faces,
    WearableClothEdge[] Edges, WearableClothBend[] Bends, WearableClothDetail[] Detail, WearableClothTriangle[] VisibleFaces,
    float HalfThickness, float StaticFriction, float KineticFriction, float Damping,
    ImmutableArray<WearableClothMaterialTriangle> Material = default, float NormalAirDrag = 0, float Density = 1,
    ImmutableArray<Vector2> MaterialCoordinates = default, Vector3 Stiffness = default);
internal readonly record struct WearableClothSupport(ulong Body, Pose Pose, Vector3 Extents, float Radius = 0,
    ImmutableArray<Vector3> HullVertices = default, ImmutableArray<WearableClothTriangle> HullFaces = default,
    uint Leaf = 0, ImmutableArray<ClothSweptGeometry.Triangle> Mesh = default);
internal readonly record struct WearableClothPose(ulong Epoch, ReadOnlyMemory<Vector3> Skin, ReadOnlyMemory<Vector3> Fallback,
    ReadOnlyMemory<WearableClothSupport> Supports, bool SceneOverflow = false, ReadOnlyMemory<Vector3> FallbackProxy = default);
internal readonly record struct WearableClothFrame(double Time, ReadOnlyMemory<WearableClothPose> Ticks,
    WearableClothPose Pose, float ClothWeight = 1);

internal enum WearableClothRefusal
{
    None,
    InvalidInput,
    StaleEpoch,
    NativeStep,
    VisibleSupport,
    VisibleFold,
    WorkLimit,
    RefusedInterval,
    SkinConstraint,
    SupportValidation,
    NativeWriteback,
    InvalidMaterial,
    ExcessStrain,
}

internal readonly record struct WearableClothWitness(int Face, int OtherFace, ulong Support, float SignedDistance,
    float Fraction);

internal enum WearableClothFitFailure { None, NoCorrection, ExcessStrain, UnresolvedSurface, WorkLimit, SkinConstraint }

internal enum WearableClothGate { Skin, ProxyStrain, VisibleMaterialStrain }
internal readonly record struct WearableClothGateWitness(WearableClothGate Gate, int Ordinal);

internal readonly record struct WearableClothStatus(WearableClothRefusal Reason, ulong Source, ulong Epoch,
    int BroadVisits = 0, int NarrowCandidates = 0, WearableClothWitness Witness = default, bool Recovered = false,
    int Tick = 0, WearableClothFitFailure FitFailure = WearableClothFitFailure.None, int NativeStatus = 0,
    WearableClothGateWitness? GateWitness = null);

internal readonly record struct WearableClothSurface(ulong Generation, ReadOnlyMemory<Vector3> Previous,
    ReadOnlyMemory<Vector3> Current, WearableClothStatus Status)
{
    internal WearableClothRefusal Refusal => Status.Reason;
    internal ulong Support => Status.Witness.Support;
}
