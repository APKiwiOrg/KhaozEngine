using System.Collections.Generic;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class SupportFeatureCorrespondence
{
    readonly Dictionary<int, int>? _projection;

    SupportFeatureCorrespondence(SupportEquivalenceQueryAnchors.Scene scene)
    {
        IEnumerable<int>? addresses = scene.AuthoredShape switch
        {
            TriangleMeshShape mesh => new AuthoredMeshInventory(mesh).CompatibilityAddresses(),
            ConvexHullShape => scene.Control.ReadAuthoredHullCompatibility(new(0)),
            _ => null,
        };
        if (addresses is null) return;

        _projection = [];
        int slot = 0;
        foreach (int address in addresses)
        {
            if (address >= 0 && !_projection.TryAdd(address, slot)) _projection[address] = -1;
            slot++;
        }
    }

    internal static SupportFeatureCorrespondence Capture(SupportEquivalenceQueryAnchors.Scene scene) => new(scene);

    internal int CompatibilityId(int authored) => _projection?.GetValueOrDefault(authored, -1) ?? authored;
}
