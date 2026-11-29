using System;
using System.Numerics;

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
internal readonly record struct WearableClothBind(ulong Source, WearableClothNode[] Nodes, WearableClothTriangle[] Faces,
    WearableClothEdge[] Edges, WearableClothBend[] Bends, WearableClothDetail[] Detail, WearableClothTriangle[] VisibleFaces,
    float HalfThickness, float StaticFriction, float KineticFriction, float Damping);
internal readonly record struct WearableClothSupport(ulong Body, Pose Pose, Vector3 Extents, float Radius = 0,
    ReadOnlyMemory<Vector3> HullVertices = default, ReadOnlyMemory<WearableClothTriangle> HullFaces = default);
internal readonly record struct WearableClothPose(ulong Epoch, ReadOnlyMemory<Vector3> Skin, ReadOnlyMemory<Vector3> Fallback,
    ReadOnlyMemory<WearableClothSupport> Supports);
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
}

internal readonly record struct WearableClothWitness(int Face, int OtherFace, ulong Support, float SignedDistance,
    float Fraction);

internal readonly record struct WearableClothStatus(WearableClothRefusal Reason, ulong Source, ulong Epoch,
    int BroadVisits = 0, int NarrowCandidates = 0, WearableClothWitness Witness = default);

internal readonly record struct WearableClothSurface(ulong Generation, ReadOnlyMemory<Vector3> Previous,
    ReadOnlyMemory<Vector3> Current, WearableClothStatus Status)
{
    internal WearableClothRefusal Refusal => Status.Reason;
    internal ulong Support => Status.Witness.Support;
}
