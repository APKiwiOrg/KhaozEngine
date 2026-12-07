namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedContactMesh
{
    private readonly object _gate = new();
    private CapsuleFeatureStatus? _topologyStatus;
    private ulong? _version;
    private CapsuleFeatureStatus _status;
    private CapsuleFeatureMesh? _mesh;
    private ulong? _fallbackVersion;
    private CapsuleFeatureStatus _fallbackStatus;
    private CapsuleFeatureMesh? _fallbackMesh;

    /// <summary>The world read gate keeps the returned placement stable while any reader uses it.</summary>
    internal CapsuleFeatureStatus Get(in AdmittedColliderLeaf leaf, SnapshotMeshShape source,
        in InstalledPoseOperator map, out CapsuleFeatureMesh? mesh)
    {
        lock (_gate)
        {
            Refresh(leaf, source, map);
            mesh = _status == CapsuleFeatureStatus.Complete ? _mesh : null;
            return _status;
        }
    }

    internal CapsuleFeatureStatus GetFeature(in AdmittedColliderLeaf leaf, SnapshotMeshShape source,
        in InstalledPoseOperator map, out CapsuleFeatureMesh? mesh)
    {
        lock (_gate)
        {
            Refresh(leaf, source, map);
            if (_status == CapsuleFeatureStatus.Complete)
            {
                mesh = _mesh;
                return _status;
            }

            // Features expose the precise refusal, including placement failures that precede topology admission.
            if (_fallbackVersion != leaf.PlacementVersion)
            {
                _fallbackStatus = PhysicsLeafGeometry.Mesh(leaf, source, map, out _fallbackMesh);
                _fallbackVersion = leaf.PlacementVersion;
            }
            mesh = _fallbackMesh;
            return _fallbackStatus;
        }
    }

    private void Refresh(in AdmittedColliderLeaf leaf, SnapshotMeshShape source, in InstalledPoseOperator map)
    {
        if (_version == leaf.PlacementVersion) return;
        _topologyStatus ??= PhysicsLeafGeometry.Mesh(leaf, source, default, out _mesh, topologyOnly: true);
        _status = _mesh is null ? _topologyStatus.Value : _mesh.RefreshPlacement(map);
        _version = leaf.PlacementVersion;
    }
}
