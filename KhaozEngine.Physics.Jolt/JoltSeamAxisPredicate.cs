using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltSeamAxisPredicate
{
    private readonly SupportSourcePolynomialWorkspace _work = new();

    internal GeometrySign AxisAgainstFace(CapsuleFeatureMesh mesh, int face, in InstalledPoseOperator map,
        in FeaturePoint axis)
    {
        if (!axis.IsExact || !map.X.IsExact || !map.Y.IsExact || !map.Z.IsExact) return GeometrySign.Unresolved;
        int[] indices = mesh.Faces[face];
        var a = mesh.LocalVertices[indices[0]];
        var b = mesh.LocalVertices[indices[1]];
        var c = mesh.LocalVertices[indices[2]];

        _work.Reset();
        var x = Edges(a, b, c, map.X.X.Value, map.Y.X.Value, map.Z.X.Value);
        var y = Edges(a, b, c, map.X.Y.Value, map.Y.Y.Value, map.Z.Y.Value);
        var z = Edges(a, b, c, map.X.Z.Value, map.Y.Z.Value, map.Z.Z.Value);
        var nx = _work.Scale(Minor(y, z), axis.X.Value);
        var ny = _work.Scale(Minor(z, x), axis.Y.Value);
        var nz = _work.Scale(Minor(x, y), axis.Z.Value);
        return _work.Sign(_work.Add(_work.Add(nx, ny), nz));
    }

    private readonly record struct EdgeComponents(SupportSourcePolynomial AC, SupportSourcePolynomial AB);

    private EdgeComponents Edges(Vector3 a, Vector3 b, Vector3 c, double x, double y, double z)
    {
        var mx = _work.Constant(x);
        var my = _work.Constant(y);
        var mz = _work.Constant(z);
        return new(_work.Linear(mx, my, mz, c, a, 0), _work.Linear(mx, my, mz, b, a, 0));
    }

    private SupportSourcePolynomial Minor(EdgeComponents first, EdgeComponents second) =>
        _work.Add(_work.Multiply(first.AC, second.AB), _work.Multiply(second.AC, first.AB), -1);
}
