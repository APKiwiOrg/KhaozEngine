using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Selects the analytic field's member of a raw fan whose represented triangles are their authored ones.</summary>
internal static class DescentIncidentFan
{
    readonly struct Rows(DescentFace[] faces) : IDescentFanRows
    {
        public bool Analytic(int index) => faces[index].Analytic;
        public MovementSurfaceFeatureKey Key(int index) => faces[index].Key;
        public MovementSupportKey Owner(int index) => faces[index].CanonicalOwner;
        public ReadOnlySpan<PhysicsEvidencePoint> Points(int index) => faces[index].Points;
    }

    internal static int Select(DescentFace[] faces, List<int> incident, IMovementAnalyticSupportSource source, Vector2 axis)
    {
        if (incident.Count == 0) throw Refuse();
        if (incident.Count == 1 && !faces[incident[0]].Analytic) return incident[0];
        if (!DescentFanTopology.IsCertified(new Rows(faces), incident, source, new(axis.X, axis.Y)) ||
            source.Describe(axis, out var named) != MovementAvailability.Known) throw Refuse();
        foreach (int f in incident)
        {
            var face = faces[f];
            if (face.Key == named.Key && face.CanonicalOwner == named.Owner &&
                DescentAnalyticIdentity.MatchesExactly(face.Points, named)) return f;
        }
        throw Refuse();
    }

    static PhysicsNavDescentEvidenceException Refuse() => new(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, PhysicsEvidenceStatus.Unavailable);
}
