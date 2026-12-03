using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>The query-independent facts of one footprint face polygon, copied from a finished polygon.</summary>
internal sealed class InstalledSupportWorldFace
{
    readonly FeaturePoint[] _vertices;
    readonly FeaturePoint[] _edges;
    readonly Vector3[] _sourceVertices;
    readonly double[] _low;
    readonly double[] _high;
    readonly int[] _topologyMeetings;

    internal int ElementId { get; }
    internal int AuthoredElementId { get; }
    internal ReadOnlySpan<FeaturePoint> Vertices => _vertices;
    internal ReadOnlySpan<FeaturePoint> Edges => _edges;
    internal ReadOnlySpan<Vector3> SourceVertices => _sourceVertices;
    internal SupportPolygonSourceMap SourceMap { get; }
    internal bool HasSource { get; }
    internal FeaturePoint Normal { get; }
    internal GeometryInterval NormalLength { get; }
    internal ReadOnlySpan<double> Low => _low;
    internal ReadOnlySpan<double> High => _high;
    internal bool IsResolved { get; }
    internal bool HasJoinIncidenceCertificate { get; }
    internal GeometrySign NormalArea { get; }
    internal GeometrySign Orientation { get; }
    internal SupportContactDomain ContactDomain { get; }
    internal SupportVerticalDomain VerticalDomain { get; }
    internal InstalledSupportMemberFacts MemberFacts { get; }

    /// <summary>Element ids of the later faces of the same leaf that share a captured edge with this face and whose
    /// meeting with it, this face first, <see cref="SupportNeighborhoodJoins.CertifiesTopologyMeeting"/> proved.</summary>
    internal ReadOnlySpan<int> TopologyMeetings => _topologyMeetings;

    internal InstalledSupportWorldFace(SupportPolygon polygon, int[] topologyMeetings)
    {
        _topologyMeetings = topologyMeetings;
        ElementId = polygon.ElementId;
        AuthoredElementId = polygon.AuthoredElementId;
        _vertices = polygon.Vertices.ToArray();
        _edges = polygon.Edges.ToArray();
        _sourceVertices = polygon.SourceVertices.ToArray();
        SourceMap = polygon.SourceMap;
        HasSource = polygon.HasSource;
        Normal = polygon.Normal;
        NormalLength = polygon.NormalLength;
        _low = [.. polygon.Low];
        _high = [.. polygon.High];
        IsResolved = polygon.IsResolved;
        HasJoinIncidenceCertificate = polygon.HasJoinIncidenceCertificate;
        NormalArea = polygon.NormalArea;
        Orientation = polygon.Orientation;
        ContactDomain = polygon.ContactDomain;
        VerticalDomain = polygon.VerticalDomain;
        MemberFacts = new(polygon);
    }
}
