using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Binds a mixed capture's raw fan to the canonical authored face, with transient path evidence under the ray's lease.</summary>
internal sealed class DescentPathCandidateCapture(IPhysicsStaticEvidence provider, IPhysicsQueryLease lease,
    OrdinaryMovementRegistration registration, IMovementAnalyticSupportSource source,
    Vector3 captureMinimum, Vector3 captureMaximum, int maximumFeatures, Func<int, PhysicsEvidenceFace> addressAt)
{
    int _remaining = maximumFeatures;
    readonly List<int> _endpointFan = [], _retainedFan = [];

    internal (MovementSurfaceFeatureKey Key, PhysicsEvidenceFace Address) Select(DescentFace[] faces,
        DescentAuthoredFace[] authored, List<int> incident, Vector2 axis, DescentFaceIndex index, double maximumAudit)
    {
        var at = new DescentPoint(axis.X, axis.Y);
        if (!EveryMemberCanProve(faces, authored, incident) ||
            source.Describe(axis, out var selection) != MovementAvailability.Known) throw Ambiguous();
        if (!DescentAnalyticIdentity.TryConfirm(source, selection, out var named)) throw IdentityUnavailable();
        if (!DescentAuthoredFace.Supports(named) || faces[incident[0]].CanonicalOwner != named.Owner) throw Ambiguous();
        var namedPoints = DescentAnalyticIdentity.AuthoredPoints(named);
        if (!DescentGeometry.Contains(namedPoints, axis.X, axis.Y)) throw Ambiguous();
        var height = DescentGeometry.Height(namedPoints, at);
        bool retainedIsComplete = Inside(at.X, lease.Origin.X, captureMinimum.X, captureMaximum.X) &&
            Inside(height, lease.Origin.Y, captureMinimum.Y, captureMaximum.Y) &&
            Inside(at.Z, lease.Origin.Z, captureMinimum.Z, captureMaximum.Z);

        // The ray can have observed any member of the tie, and independently packed leaves can overlap or part there.
        // No member is skipped. Each proves its own authored path to the same canonical address.
        int retainedCanonical = -1;
        bool reachedAny = false;
        PhysicsEvidenceFace canonical = default;
        foreach (int member in incident)
        {
            PhysicsEvidenceFace reached;
            var points = authored[member].Points;
            if (retainedIsComplete && DescentGeometry.Contains(points, axis.X, axis.Y) &&
                DescentGeometry.Height(points, at).Equals(height))
            {
                if (retainedCanonical < 0)
                    retainedCanonical = DescentAuthoredFan.SelectEndpoint(authored, index, source, axis, named, height,
                        _retainedFan, maximumAudit);
                if (!_retainedFan.Contains(member)) throw Ambiguous();
                reached = addressAt(retainedCanonical);
            }
            else if (ConnectedFace(addressAt(member), faces[member], authored[member], axis, named, height) is { } connected)
                reached = connected;
            else throw Ambiguous();
            if (reachedAny && !SameAddress(canonical, reached)) throw Ambiguous();
            canonical = reached;
            reachedAny = true;
        }
        return (named.Key, canonical);
    }

    static bool EveryMemberCanProve(DescentFace[] faces, DescentAuthoredFace[] authored, List<int> fan)
    {
        for (int i = 0; i < fan.Count; i++)
        {
            var face = faces[fan[i]];
            if (!face.Analytic || !authored[fan[i]].SupportsPath ||
                face.CanonicalOwner != faces[fan[0]].CanonicalOwner) return false;
            for (int j = 0; j < i; j++)
                if (faces[fan[j]].Key == face.Key) return false;
        }
        return fan.Count != 0;
    }

    static bool Inside(DescentNumber world, float origin, float minimum, float maximum)
    {
        var local = world - new DescentNumber(origin);
        return new DescentNumber(minimum) <= local && local <= new DescentNumber(maximum);
    }

    PhysicsEvidenceFace? ConnectedFace(PhysicsEvidenceFace address, DescentFace witness, DescentAuthoredFace witnessAuthored,
        Vector2 axis, MovementSurfaceFeature named, DescentNumber endpointHeight)
    {
        var at = new DescentPoint(axis.X, axis.Y);
        if (!DescentAuthoredPath.TryMap(witness.Points, witnessAuthored.Points, at, witness.AuthoredDriftMetres, out var start))
            return null;

        // Every mapped point is within the witness audit in XZ. Intermediate slopes have no vertical drift bound.
        var origin = lease.Origin;
        float reach = witness.AuthoredDriftMetres;
        var minimum = new Vector3(Lower(axis.X, origin.X, reach), -float.MaxValue, Lower(axis.Y, origin.Z, reach));
        var maximum = new Vector3(-Lower(-axis.X, -origin.X, reach), float.MaxValue, -Lower(-axis.Y, -origin.Z, reach));
        var authored = new List<DescentAuthoredFace>();
        var addresses = new List<PhysicsEvidenceFace>();
        int seed = -1;
        if (_remaining == 0) PhysicsNavDescentCapture.RequireComplete(PhysicsEvidenceStatus.CapacityExceeded);
        var status = provider.CaptureStaticEvidence(lease, minimum, maximum, _remaining, Visit);
        PhysicsNavDescentCapture.RequireComplete(status);
        if (seed < 0) return null;
        var rows = authored.ToArray();
        int canonical = DescentAuthoredFan.SelectEndpoint(rows, null, source, axis, named, endpointHeight, _endpointFan);
        return DescentAuthoredPath.Reaches(rows, source, start, at, seed, canonical) ? addresses[canonical] : null;

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            if (_remaining == 0) return false;
            _remaining--;
            if (face.Kind != PhysicsEvidenceKind.Triangle || !registration.IsAnalyticStatic(face.Static)) return true;
            if (registration.BindCapturedFeature(lease, face.Static, face.Feature, out var owner, out _) != MovementAvailability.Known)
                throw IdentityUnavailable();
            var represented = PhysicsNavDescentCapture.WorldPoints(face.Kind, vertices, origin);
            if (!DescentAnalyticIdentity.TryResolve(source, owner, face.Feature, represented, face.AuthoredDriftMetres,
                out var resolved)) throw IdentityUnavailable();
            if (SameAddress(face, address))
            {
                if (seed >= 0 || !IsSameTriangle(witness.Points, witnessAuthored, represented, resolved))
                    throw IdentityUnavailable();
                seed = authored.Count;
            }
            addresses.Add(face);
            authored.Add(resolved);
            return true;
        }
    }

    // Static evidence fixes a triangle's coordinates and winding, never its starting vertex.
    static bool IsSameTriangle(ReadOnlySpan<PhysicsEvidencePoint> retained, DescentAuthoredFace retainedAuthored,
        ReadOnlySpan<PhysicsEvidencePoint> again, DescentAuthoredFace againAuthored)
    {
        for (int rotation = 0; rotation < 3; rotation++)
            if (DescentGeometry.SameFromVertex(retained, again, rotation) &&
                retainedAuthored.IsSameFeature(againAuthored, rotation)) return true;
        return false;
    }

    internal static bool SameAddress(PhysicsEvidenceFace first, PhysicsEvidenceFace second) =>
        first.Static == second.Static && first.Leaf == second.Leaf && first.Feature == second.Feature;

    static float Lower(float world, float origin, float reach)
    {
        var exact = new DescentNumber(world) - new DescentNumber(origin) - new DescentNumber(reach);
        float bound = (float)Math.Clamp(exact.Value, -float.MaxValue, float.MaxValue);
        return bound > -float.MaxValue && new DescentNumber(bound) > exact ? FloatUlp.Down(bound) : bound;
    }

    static PhysicsNavDescentEvidenceException Ambiguous() =>
        new(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, PhysicsEvidenceStatus.Unavailable);

    static PhysicsNavDescentEvidenceException IdentityUnavailable() =>
        new(PhysicsNavDescentEvidenceReason.IdentityUnavailable, PhysicsEvidenceStatus.Unavailable);
}
