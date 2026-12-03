namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedContactMesh
{
    private readonly object _gate = new();
    private ulong? _version;
    private CapsuleFeatureStatus _status;
    private CapsuleFeatureMesh? _mesh;

    internal CapsuleFeatureStatus Get(in AdmittedColliderLeaf leaf, SnapshotMeshShape source,
        in InstalledPoseOperator map, out CapsuleFeatureMesh? mesh)
    {
        lock (_gate)
        {
            if (_version != leaf.PlacementVersion)
            {
                _status = PhysicsLeafGeometry.Mesh(leaf, source, map, out _mesh);
                _version = leaf.PlacementVersion;
            }
            mesh = _mesh;
            return _status;
        }
    }
}
