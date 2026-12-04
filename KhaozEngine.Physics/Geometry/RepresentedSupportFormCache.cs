namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedSupportFormCache
{
    private readonly object _gate = new();
    private ulong _version;
    private RepresentedSupportForm? _form;

    internal RepresentedSupportForm Get(in AdmittedColliderLeaf leaf)
    {
        lock (_gate)
        {
            if (_form is not null && _version == leaf.PlacementVersion) return _form;
            var captured = RepresentedSupportForm.Capture(leaf);
            // The capture observer can publish the same placement in a nested read.
            if (_form is not null && _version == leaf.PlacementVersion) return _form;
            _version = leaf.PlacementVersion;
            _form = captured;
            return captured;
        }
    }

    internal CapsuleFeaturePolyhedron? ReadSolid(ulong version)
    {
        lock (_gate)
            return _version == version ? _form?.Solid : null;
    }
}
