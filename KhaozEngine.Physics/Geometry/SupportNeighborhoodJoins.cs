using System;

namespace KhaozEngine.Physics.Geometry;

/// <summary>The convex join test. Two polygons are joined when they may meet within the band and every vertex of
/// each certainly lies at most the band above the other's plane. Its verdict is geometric for every pair, inside one
/// static and across statics, so a scene's partition into statics cannot change it. Two faces of one installed leaf
/// that share a captured edge may take the meeting from their world form, which certified that same meeting once.
/// Polygons that cross each other's planes, such as a ramp sunk into a floor, are not joined.</summary>
internal static class SupportNeighborhoodJoins
{
    static readonly double Apart = System.Math.ScaleB(1, -400);
    /// <summary>Positive when joined, negative when not, unresolved when the bounded arithmetic fails.</summary>
    internal static GeometrySign Joined(SupportPolygon first, SupportPolygon second, double band,
        SupportSegmentPolygon kernel) => Joined(first, second, band, kernel, null, 0, 0);

    /// <summary>With <paramref name="topologyMeeting"/>, from <see cref="TopologyMeets"/>, the pair's meeting comes
    /// from its world form's certified shared edge. The bounds and mutual-below certification still run.</summary>
    internal static GeometrySign Joined(SupportPolygon first, SupportPolygon second, double band,
        SupportSegmentPolygon kernel, SupportSourceIncidence? incidence, int firstIndex, int secondIndex,
        bool topologyMeeting = false)
    {
        if (!BoundsOverlap(first, second) && SupportGeometry.BoxGap(first.Low, first.High, second.Low, second.High) > band)
            return GeometrySign.Negative;
        GeometrySign below = Below(first, second, band);
        if (below != GeometrySign.Positive) return below;
        below = Below(second, first, band);
        if (below != GeometrySign.Positive) return below;
        if (topologyMeeting && band == SupportJoinIncidence.ContactBand) return GeometrySign.Positive;
        if (band == SupportJoinIncidence.ContactBand && incidence is not null &&
            incidence.ProvesMeeting(firstIndex, secondIndex)) return GeometrySign.Positive;
        return Meeting(first, second, band, kernel);
    }

    /// <summary>Whether <paramref name="first"/> carries a certified meeting with <paramref name="second"/>: both
    /// are faces of one world form leaf, <paramref name="first"/> has the lower face index within that leaf, and
    /// they share a captured edge whose meeting <see cref="CertifiesTopologyMeeting"/> proved. The form stores
    /// each meeting on the lower face only, so the reversed pair reads false. Element ids within a leaf follow
    /// face index, so member order passes the faces this way round.</summary>
    internal static bool TopologyMeets(SupportPolygon first, SupportPolygon second) =>
        first.Static == second.Static && first.TopologyMeetings.Contains(second.ElementId);

    /// <summary>Whether the meeting step of the join test at the contact band is certainly positive for two
    /// faces of one leaf that share a captured edge, with <paramref name="first"/> the lower element id. The source
    /// incidence step, when it applies, also returns positive, so this is the meeting the query would prove. A
    /// refused or negative meeting leaves the pair to the geometric join.</summary>
    internal static bool CertifiesTopologyMeeting(SupportPolygon first, SupportPolygon second,
        SupportSegmentPolygon kernel) =>
        Meeting(first, second, SupportJoinIncidence.ContactBand, kernel) == GeometrySign.Positive;

    static GeometrySign Meeting(SupportPolygon first, SupportPolygon second, double band, SupportSegmentPolygon kernel)
    {
        if (band == SupportJoinIncidence.ContactBand && SupportJoinIncidence.CommonVertex(first, second))
            return GeometrySign.Positive;
        // The distance between two convex polygons is attained with a point on an edge of one of them.
        GeometrySign meets = Meets(first, second, band, kernel);
        return meets != GeometrySign.Negative ? meets : Meets(second, first, band, kernel);
    }

    static GeometrySign Below(SupportPolygon vertices, SupportPolygon plane, double band)
    {
        // Exact horizontal heights are zero. The released outward zero-height enclosure is
        // far inside the represented band for this bounded arithmetic certificate.
        if (band == SupportJoinIncidence.ContactBand && SupportJoinIncidence.SamePlane(vertices, plane))
            return GeometrySign.Positive;
        foreach (FeaturePoint vertex in vertices.Vertices)
        {
            GeometryInterval height = plane.Height(vertex);
            if (!height.IsResolved) return GeometrySign.Unresolved;
            if (height.Upper > band) return GeometrySign.Negative;
        }
        return GeometrySign.Positive;
    }

    static GeometrySign Meets(SupportPolygon edges, SupportPolygon polygon, double band, SupportSegmentPolygon kernel)
    {
        for (int i = 0; i < edges.Edges.Length; i++)
        {
            SupportDistance distance = kernel.Measure(edges.Vertices[i], edges.Edges[i], polygon, band);
            if (!distance.IsResolved) return GeometrySign.Unresolved;
            if (distance.Lower <= band) return GeometrySign.Positive;
        }
        return GeometrySign.Negative;
    }

    static bool BoundsOverlap(SupportPolygon first, SupportPolygon second)
    {
        for (int axis = 0; axis < 3; axis++)
            if (first.High[axis] < second.Low[axis] || second.High[axis] < first.Low[axis]) return false;
        return true;
    }

    // A raw axis gap greater than twice the band plus 2^-400 proves the released
    // outward BoxGap lower bound exceeds the band. It cannot bypass a refusal.
    internal static bool Separated(SupportPolygon first, SupportPolygon second, double band)
    {
        double apart = 2 * band + Apart;
        for (int axis = 0; axis < 3; axis++)
            if (second.Low[axis] - first.High[axis] > apart || first.Low[axis] - second.High[axis] > apart) return true;
        return false;
    }
}
