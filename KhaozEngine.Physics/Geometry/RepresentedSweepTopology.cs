using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedSweepTopology
{
    Vector3[] _vertices;
    static readonly int[][] BoxFaces = [[0, 4, 6, 2], [1, 3, 7, 5], [0, 1, 5, 4],
        [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6]];
    static readonly int[][] TriangleFaces = [[0, 1, 2]];
    static readonly (int A, int B)[] BoxEdges = [(0, 1), (0, 2), (0, 4), (1, 3), (1, 5), (2, 3),
        (2, 6), (3, 7), (4, 5), (4, 6), (5, 7), (6, 7)];
    static readonly (int A, int B)[] TriangleEdges = [(0, 1), (1, 2), (2, 0)];
    int[][] _faces;
    (int A, int B)[] _edges;
    internal bool IsTriangle { get; }
    internal bool IsHull { get; }
    internal SupportCurvedShape? Curved { get; private set; }
    internal float Radius { get; private set; }
    internal float HalfLength { get; private set; }
    internal bool IsRound => Curved is SupportCurvedShape.Sphere or SupportCurvedShape.Capsule;
    internal Vector3 Half { get; private set; }
    internal int VertexCount => _vertices.Length;
    internal int FaceCount => _faces.Length;
    internal int SurfaceCount => _faces.Length;
    internal int EdgeCount => _edges.Length;
    internal int FeatureCount => SurfaceCount + EdgeCount + VertexCount + (IsTriangle || Curved.HasValue ? 0 : 1);

    internal RepresentedSweepTopology(Vector3 half) : this(CapsuleFeatureTopology.BoxVertices(half), BoxFaces, BoxEdges)
        => Half = half;

    internal void SetBox(Vector3 half)
    {
        Half = half;
        CapsuleFeatureTopology.WriteBoxVertices(half, _vertices);
    }

    internal RepresentedSweepTopology(Vector3[] vertices, int[][] faces, (int A, int B)[] edges, bool isHull = false)
    {
        _vertices = vertices;
        _faces = faces;
        _edges = edges;
        IsHull = isHull;
    }

    internal RepresentedSweepTopology(SupportCurvedShape kind, float radius, float halfLength)
        : this(new Vector3[halfLength == 0 ? 1 : 2], [],
            halfLength == 0 ? [] : [(0, 1)])
    {
        SetCurved(kind, radius, halfLength);
    }

    internal void SetCurved(SupportCurvedShape kind, float radius, float halfLength)
    {
        Curved = kind;
        Radius = radius;
        HalfLength = halfLength;
        if (_vertices.Length == 1) return;
        _vertices[0] = new(0, -halfLength, 0);
        _vertices[1] = new(0, halfLength, 0);
    }

    internal void SetHull(Vector3[] vertices, int[][] faces, (int A, int B)[] edges)
    {
        _vertices = vertices;
        _faces = faces;
        _edges = edges;
    }

    internal RepresentedSweepTopology(Vector3 a, Vector3 b, Vector3 c)
        : this(new Vector3[3], TriangleFaces, TriangleEdges)
    {
        IsTriangle = true;
        SetTriangle(a, b, c);
    }

    internal void SetTriangle(Vector3 a, Vector3 b, Vector3 c)
    {
        _vertices[0] = a;
        _vertices[1] = b;
        _vertices[2] = c;
    }

    internal Vector3 Vertex(int index) => _vertices[index];
    internal int FaceVertex(int face, int index) => _faces[face][index];
    internal int InteriorFaceVertex(int face, int index) => _faces[face][index];
    internal int InteriorFaceSize(int face) => _faces[face].Length;
    internal (int A, int B) Edge(int index) => _edges[index];
}

internal delegate bool SweepSourceSample(in InstalledSweepLeaf leaf, Vector3 centre, Vector3 delta,
    float fraction, out CapsuleSweepSourceSample sample);
internal delegate bool SweepSourceError(in InstalledSweepLeaf leaf, Vector3 centre, Vector3 delta, float half,
    out double error);

internal readonly record struct InstalledSweepLeaf(RepresentedSweepTopology Geometry, Pose Pose,
    InstalledPoseOperator Map, Pose ParentPose = default, Pose LocalPose = default,
    SweepSourceSample? SampleSource = null, SweepSourceError? SourceError = null, double MinimumSourceError = 0,
    bool Operational = false)
{
    internal bool TryOperationalError(Vector3 centre, Vector3 delta, float half, out double error)
    {
        error = 0;
        return SourceError is { } source && source(this, centre, delta, half, out error) &&
            double.IsFinite(error) && error >= MinimumSourceError;
    }
}
