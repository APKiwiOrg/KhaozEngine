using System;
using System.Linq;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

internal sealed partial class SupportFootprintScene
{
    void CaptureAuthored(JoltPhysicsWorld world, StaticHandle owner, PhysicsShape shape, Pose pose)
    {
        var roster = JoltCurvedInstallationOracle.Flatten(shape);
        var curvedLeaves = Enumerable.Range(0, roster.Count)
            .Where(leaf => JoltCurvedInstallationOracle.IsCurved(roster[leaf].Shape)).ToHashSet();
        if (curvedLeaves.Count > 0)
        {
            var curved = SupportFootprintCurvedProofOracle.RepresentedJoltParts(roster, pose, owner);
            installedCurves.Add(owner, curved);
            Curves.AddRange(curved.Select(part => part.Tangent));
        }
        if (curvedLeaves.Count == roster.Count) return;

        foreach (var face in JoltFootprintOracle.CapturePolyhedra(world, owner, curvedLeaves))
        {
            Faces.Add(face.Face);
            CapturedFaces.Add(face);
        }
        if (shape is TriangleMeshShape) Meshes.Add(owner);
    }

    internal void Capture(StaticHandle owner)
    {
        if (installedCurves.ContainsKey(owner))
            throw new NotSupportedException("Curved fixtures require authored geometry to recapture their oracle.");

        Faces.RemoveAll(f => f.Static == owner);
        Curves.RemoveAll(f => f.Static == owner);
        CapturedFaces.RemoveAll(f => f.Face.Static == owner);
        foreach (var face in JoltFootprintOracle.CapturePolyhedra((JoltPhysicsWorld)Physics, owner, excludedLeaves: null))
        {
            Faces.Add(face.Face);
            CapturedFaces.Add(face);
        }
    }
}

internal static partial class SupportFootprintScenes
{
    internal static SupportFootprintResult PublishTestFootprint(SupportFootprintProof collector,
        IPhysicsWorld receiver, IPhysicsQueryLease lease, Span<SupportFootprintMember> members, Span<ulong> joins,
        bool certificationJoins)
    {
        var payload = collector.Evaluate(members.Length, joins.Length, certificationJoins, default);
        if (payload.Status != CapsuleFeatureStatus.Complete) return payload;
        var result = SupportFootprintResult.Completed(receiver, lease, payload.Members, payload.Witnesses,
            payload.AxisVerdict, payload.FootVerdict);
        collector.CopyTo(members, joins, default);
        return result;
    }
}
