using System;
using System.Collections.Generic;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Locomotion.Contacts;

/// <summary>Reads which elements beyond the exact band have a certified lower separation bound that reaches it.</summary>
internal static class CertifiedBandReach
{
    // No valid member lies farther beyond the band than its widest admissible bound. The contract admits bands up to 1 cm.
    internal static float Probe(float band) => Math.Min(band + StatedErrorCeilings.MemberWidth, 0.01f);

    internal static HashSet<(StaticHandle Static, int Element)> Read(SupportEquivalenceQueryAnchor question,
        IPhysicsSupportNeighborhood receiver, IPhysicsQueryLease lease,
        IReadOnlyDictionary<(StaticHandle Static, int Element), Func<SupportElement, bool>> beyond, out string? failure)
    {
        // The wider question obliges each element to appear, so no bound comes from the response under audit.
        failure = null;
        var reaching = new HashSet<(StaticHandle, int)>();
        if (beyond.Count == 0) return reaching;
        var elements = new SupportElement[SupportNeighborhoodResult.MaximumElements];
        var joins = new ulong[elements.Length * SupportNeighborhoodResult.JoinWordsFor(elements.Length)];
        var wide = receiver.QuerySupportNeighborhood(lease, new(question.Radius, question.Length), question.Pose,
            Probe(question.Band), elements, joins, QueryFilter.StaticsOnly);
        if (wide.Status != CapsuleFeatureStatus.Complete)
        {
            failure = "no certified separation bounds at the wider band";
            return reaching;
        }
        var published = new Dictionary<(StaticHandle, int), SupportElement>();
        bool distinct = true;
        foreach (var element in elements.AsSpan(0, wide.Elements))
            distinct &= published.TryAdd((element.Static, element.ElementId), element);
        foreach (var (id, encloses) in beyond)
        {
            if (!distinct || !published.TryGetValue(id, out var element) || !double.IsFinite(element.SeparationLower) ||
                !double.IsFinite(element.SeparationUpper) ||
                element.SeparationUpper - element.SeparationLower > StatedErrorCeilings.MemberWidth || !encloses(element))
                failure ??= $"element {id.Element} has no certified separation at the wider band";
            else if (element.SeparationLower <= question.Band) reaching.Add(id);
        }
        return reaching;
    }
}
