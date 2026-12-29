using System.Numerics;

namespace KhaozEngine.Render3D
{
    /// <summary>One named glTF node read by <see cref="GltfLoader.LoadNamedNodes"/>: its glTF
    /// <see cref="Name"/> and its <see cref="WorldTransform"/>, the node's local matrix composed with every
    /// ancestor's in row-vector order (<c>local * parent * ... * root</c>). This is the same matrix
    /// <see cref="GltfLoader.Load(string)"/> bakes into a mesh node's vertices, so transforming a point by it lands in the
    /// loaded mesh's space. Empties (nodes with no mesh) are included, which makes an authored empty a socket for
    /// attaching another mesh, a muzzle or an exhaust point.</summary>
    /// <param name="Name">The node's glTF name, never null or empty.</param>
    /// <param name="WorldTransform">The node's world matrix in the loaded mesh's space.</param>
    public readonly record struct GltfNamedNode(string Name, Matrix4x4 WorldTransform);
}
