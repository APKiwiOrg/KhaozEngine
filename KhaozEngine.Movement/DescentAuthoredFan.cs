using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>Certifies fans of authenticated authored faces. Represented geometry never enters these predicates.</summary>
internal static class DescentAuthoredFan
{
    readonly struct Rows(DescentAuthoredFace[] faces) : IDescentFanRows
    {
        public bool Analytic(int index) => true;
        public MovementSurfaceFeatureKey Key(int index) => faces[index].Key;
        public MovementSupportKey Owner(int index) => faces[index].Owner;
        public ReadOnlySpan<PhysicsEvidencePoint> Points(int index) => faces[index].Points;
    }

    internal static bool IsCertified(DescentAuthoredFace[] faces, List<int> fan, IMovementAnalyticSupportSource source,
        DescentPoint at) => DescentFanTopology.IsCertified(new Rows(faces), fan, source, at);

    internal static int SelectEndpoint(DescentAuthoredFace[] faces, DescentFaceIndex? retained,
        IMovementAnalyticSupportSource source, Vector2 axis, MovementSurfaceFeature named, DescentNumber height,
        List<int> fan, double maximumAudit = 0)
    {
        var at = new DescentPoint(axis.X, axis.Y);
        fan.Clear();
        if (retained is null)
        {
            for (int f = 0; f < faces.Length; f++) Add(f);
        }
        else
        {
            // The index holds represented bounds. Each authored vertex lies within its face's audit of a represented one.
            var candidates = retained.Query(Math.BitDecrement(axis.X - maximumAudit), Math.BitDecrement(axis.Y - maximumAudit),
                Math.BitIncrement(axis.X + maximumAudit), Math.BitIncrement(axis.Y + maximumAudit));
            foreach (int f in candidates) Add(f);
        }
        if (!IsCertified(faces, fan, source, at)) throw Ambiguous();
        foreach (int f in fan)
            if (faces[f].Key == named.Key) return f;
        throw Ambiguous();

        void Add(int f)
        {
            // The installed row under the named key is compared before eligibility, containment or height can drop it.
            if (faces[f].Key == named.Key && (faces[f].Owner != named.Owner || !faces[f].Matches(named)))
                throw new PhysicsNavDescentEvidenceException(PhysicsNavDescentEvidenceReason.IdentityUnavailable,
                    PhysicsEvidenceStatus.Unavailable);
            if (!faces[f].SupportsPath) return;
            var points = faces[f].Points;
            if (DescentGeometry.Contains(points, axis.X, axis.Y) && DescentGeometry.Height(points, at).Equals(height))
                fan.Add(f);
        }
    }

    static PhysicsNavDescentEvidenceException Ambiguous() =>
        new(PhysicsNavDescentEvidenceReason.RawAssociationAmbiguous, PhysicsEvidenceStatus.Unavailable);
}
