using System.Collections.Generic;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class SupportFeatureCorrespondence
{
    readonly Dictionary<int, int>? _projection;

    internal static SupportFeatureCorrespondence Capture(SupportEquivalenceQueryAnchors.Scene scene) =>
        new(scene.AuthoredShape switch
        {
            TriangleMeshShape mesh => new AuthoredMeshInventory(mesh).CompatibilityAddresses(),
            ConvexHullShape => scene.Control.ReadAuthoredHullCompatibility(new(0)),
            _ => null,
        });

    internal SupportFeatureCorrespondence(IEnumerable<int>? addresses)
    {
        if (addresses is null) return;

        _projection = [];
        int slot = 0;
        foreach (int address in addresses)
        {
            if (address >= 0) _projection.TryAdd(address, slot);
            slot++;
        }
    }

    internal int CompatibilityId(int authored) => _projection?.GetValueOrDefault(authored, -1) ?? authored;
}
