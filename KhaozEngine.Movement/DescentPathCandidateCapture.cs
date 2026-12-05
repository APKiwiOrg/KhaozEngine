using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Captures transient authored path evidence under the represented ray's lease.</summary>
internal sealed class DescentPathCandidateCapture(IPhysicsStaticEvidence provider, IPhysicsQueryLease lease,
    OrdinaryMovementRegistration registration, IMovementAnalyticSupportSource source,
    Vector3 captureMinimum, Vector3 captureMaximum, int maximumFeatures, Func<int, PhysicsEvidenceFace> addressAt)
{
    int _remaining = maximumFeatures;
    readonly List<int> _endpointFan = [];

    internal (MovementSurfaceFeatureKey Key, PhysicsEvidenceFace Address) Select(DescentFace[] faces, DescentAuthoredFace[] authored,
        List<int> incident, Vector2 axis, DescentFaceIndex index, double maximumDrift)
    {
        var at = new DescentPoint(axis.X, axis.Y);
        if (!DescentIncidentFan.IsCertified(faces, incident, source, at, null) ||
            source.Describe(axis, out var named) != MovementAvailability.Known || !DescentAuthoredFace.Supports(named))
            throw Ambiguous();
        var namedPoints = DescentAnalyticIdentity.AuthoredPoints(named);
        if (!DescentGeometry.Contains(namedPoints, axis.X, axis.Y)) throw Ambiguous();
        var height = DescentGeometry.Height(namedPoints, at);

        if (Inside(at.X, lease.Origin.X, captureMinimum.X, captureMaximum.X) &&
            Inside(height, lease.Origin.Y, captureMinimum.Y, captureMaximum.Y) &&
            Inside(at.Z, lease.Origin.Z, captureMinimum.Z, captureMaximum.Z))
        {
            foreach (int witness in incident)
            {
                if (!authored[witness].SupportsPath || faces[witness].CanonicalOwner != named.Owner) continue;
                var points = authored[witness].Points;
                if (!DescentGeometry.Contains(points, axis.X, axis.Y) || !DescentGeometry.Height(points, at).Equals(height)) continue;
                int canonical = DescentIncidentFan.SelectEndpoint(faces, index, authored, source, axis, named, height, _endpointFan, maximumDrift);
                return (named.Key, addressAt(canonical));
            }
        }
        foreach (int witness in incident)
            if (authored[witness].SupportsPath && faces[witness].CanonicalOwner == named.Owner &&
                ConnectedFace(addressAt(witness), faces[witness], authored[witness], axis, named, height) is { } canonical)
                return (named.Key, canonical);
        throw Ambiguous();
    }

    static bool Inside(DescentNumber world, float origin, float minimum, float maximum)
    {
        var local = world - new DescentNumber(origin);
        return new DescentNumber(minimum) <= local && local <= new DescentNumber(maximum);
    }

    PhysicsEvidenceFace? ConnectedFace(PhysicsEvidenceFace address, DescentFace witness, DescentAuthoredFace witnessSource,
        Vector2 axis, MovementSurfaceFeature named, DescentNumber endpointHeight)
    {
        var at = new DescentPoint(axis.X, axis.Y);
        var start = at;
        if (witness.AuthoredDriftMetres > 0 &&
            !DescentAuthoredPath.TryMap(witness.Points, witnessSource.Points, at, witness.AuthoredDriftMetres, out start))
            return null;

        // Every mapped point is within the witness audit in XZ. Intermediate slopes have no vertical drift bound.
        var origin = lease.Origin;
        float reach = witness.AuthoredDriftMetres;
        var minimum = new Vector3(Lower(axis.X, origin.X, reach), -float.MaxValue, Lower(axis.Y, origin.Z, reach));
        var maximum = new Vector3(-Lower(-axis.X, -origin.X, reach), float.MaxValue, -Lower(-axis.Y, -origin.Z, reach));
        var faces = new List<DescentFace>();
        var authored = new List<DescentAuthoredFace>();
        var addresses = new List<PhysicsEvidenceFace>();
        int seed = -1;
        if (_remaining == 0) PhysicsNavDescentCapture.RequireComplete(PhysicsEvidenceStatus.CapacityExceeded);
        var status = provider.CaptureStaticEvidence(lease, minimum, maximum, _remaining, Visit);
        PhysicsNavDescentCapture.RequireComplete(status);
        if (seed < 0) return null;
        var rows = faces.ToArray();
        var points = authored.ToArray();
        int canonical = DescentIncidentFan.SelectEndpoint(rows, null, points, source, axis, named, endpointHeight, _endpointFan);
        return DescentAuthoredPath.Reaches(rows, points, source, start, at, seed, canonical) ? addresses[canonical] : null;

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> vertices)
        {
            if (_remaining == 0) return false;
            _remaining--;
            if (face.Kind != PhysicsEvidenceKind.Triangle || !registration.IsAnalyticStatic(face.Static)) return true;
            if (registration.BindCapturedFeature(lease, face.Static, face.Feature, out var owner, out _) != MovementAvailability.Known)
                throw IdentityUnavailable();
            var represented = PhysicsNavDescentCapture.WorldPoints(face.Kind, vertices, origin);
            if (!DescentAnalyticIdentity.TryAuthenticate(source, owner, face.Feature, represented, face.AuthoredDriftMetres,
                out var feature, out int permutation)) throw IdentityUnavailable();
            if (SameAddress(face, address))
            {
                if (seed >= 0 || feature.Key != witness.Key || feature.Owner != witness.CanonicalOwner ||
                    !witnessSource.Matches(feature) || !witness.Points.SequenceEqual(represented)) throw IdentityUnavailable();
                seed = faces.Count;
            }
            addresses.Add(face);
            faces.Add(new(feature.Key, owner, true, face.Kind, represented, default, 0, 0, feature.Owner)
                { AuthoredDriftMetres = face.AuthoredDriftMetres });
            authored.Add(new(feature, permutation));
            return true;
        }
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
