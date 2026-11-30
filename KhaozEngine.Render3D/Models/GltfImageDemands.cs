using System;
using System.Collections.Generic;
using KhaozEngine.Render2D;

namespace KhaozEngine.Render3D;

internal struct GltfImageDemands
{
    private string? firstIdentity;
    private ImageDecodeDemand firstDemand;
    private Dictionary<string, ImageDecodeDemand>? additional;

    // The inline entry charges its digest and fields. Additional entries include dictionary resize overlap.
    internal readonly long WorkspaceBytes => firstIdentity is null ? 0 : 320L + 512L * (additional?.Count ?? 0);

    internal readonly bool TryGetValue(string identity, out ImageDecodeDemand evaluated)
    {
        if (string.Equals(firstIdentity, identity, StringComparison.Ordinal))
        {
            evaluated = firstDemand;
            return true;
        }
        if (additional is not null)
            return additional.TryGetValue(identity, out evaluated);

        evaluated = default;
        return false;
    }

    internal void Add(string identity, ImageDecodeDemand evaluated)
    {
        if (firstIdentity is null)
        {
            firstIdentity = identity;
            firstDemand = evaluated;
            return;
        }
        (additional ??= new(StringComparer.Ordinal)).Add(identity, evaluated);
    }
}
