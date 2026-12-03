using System;
using KhaozEngine.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

/// <summary>Independent limits on the error intervals a support answer may state about itself.</summary>
internal static class StatedErrorCeilings
{
    // No member may claim a separation looser than this, so nothing farther beyond the band can belong.
    internal const float MemberWidth = 0.001f;

    /// <summary>The documented closest-feature publication ceilings for position, separation width and normals.</summary>
    internal static bool Feature(in CapsuleFeatureResult result, ReadOnlySpan<CapsuleIncidentFace> incident)
    {
        bool within = Within(result.PositionErrorMetres, PositionCeiling) && Within(result.NormalError, NormalCeiling) &&
            R.From(result.SeparationUpper) - R.From(result.SeparationLower) <= WidthCeiling;
        foreach (var face in incident) within &= Within(face.NormalError, NormalCeiling);
        return within;
    }

    // A convex element's closest points to a segment span no more than the segment, and its normal turns by that span
    // over the radius. A planar element passes an infinite radius.
    internal static bool Member(in SupportElement member, float probeLength, double radius) =>
        Within(member.PositionErrorMetres, R.From(probeLength) + PositionCeiling) &&
        Within(member.NormalError, R.From(radius > 0 ? probeLength / radius : 0) + NormalCeiling) &&
        R.From(member.SeparationUpper) - R.From(member.SeparationLower) <= R.From(MemberWidth);

    static bool Within(float stated, R ceiling) => float.IsFinite(stated) && R.From(stated) <= ceiling;
}
