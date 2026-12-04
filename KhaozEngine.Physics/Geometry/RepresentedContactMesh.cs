namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedContactMesh
{
    private readonly object _gate = new();
    private CapsuleFeatureStatus? _topologyStatus;
    private ulong? _version;
    private CapsuleFeatureStatus _status;
    private CapsuleFeatureMesh? _mesh;

    /// <summary>The world read gate keeps the returned placement stable while any reader uses it.</summary>
    internal CapsuleFeatureStatus Get(in AdmittedColliderLeaf leaf, SnapshotMeshShape source,
        in InstalledPoseOperator map, out CapsuleFeatureMesh? mesh)
    {
        lock (_gate)
        {
            if (_version != leaf.PlacementVersion)
            {
                _topologyStatus ??= PhysicsLeafGeometry.Mesh(leaf, source, default, out _mesh, topologyOnly: true);
                _status = _mesh is null ? _topologyStatus.Value : _mesh.RefreshPlacement(map);
                _version = leaf.PlacementVersion;
            }
            mesh = _status == CapsuleFeatureStatus.Complete ? _mesh : null;
            return _status;
        }
    }
}
