using System.Collections.Generic;
using KhaozEngine.Render2D;

namespace KhaozEngine.Render3D;

internal struct GltfImageDemands
{
    private int? firstIndex;
    private ImageDecodeDemand firstDemand;
    private Dictionary<int, ImageDecodeDemand>? additional;

    // The inline entry charges its fields. Additional entries include dictionary resize overlap.
    internal readonly long WorkspaceBytes => firstIndex is null ? 0 : 64L + 512L * (additional?.Count ?? 0);

    internal readonly bool TryGetValue(int imageIndex, out ImageDecodeDemand evaluated)
    {
        if (firstIndex == imageIndex)
        {
            evaluated = firstDemand;
            return true;
        }
        if (additional is not null)
            return additional.TryGetValue(imageIndex, out evaluated);

        evaluated = default;
        return false;
    }

    internal void Add(int imageIndex, ImageDecodeDemand evaluated)
    {
        if (firstIndex is null)
        {
            firstIndex = imageIndex;
            firstDemand = evaluated;
            return;
        }
        (additional ??= new()).Add(imageIndex, evaluated);
    }
}
