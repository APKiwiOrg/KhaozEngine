using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Movement;

internal sealed class ContactTerrainPreparation(PhysicsNavDescentEvidence evidence, NavAreaFilter areas, MoveTuning tuning)
{
    readonly Dictionary<HashSet<int>, ContactTerrainBandIndex> _bands = new(HashSet<int>.CreateSetComparer());

    internal ContactTerrainColumnCache Columns { get; } = new(evidence, areas);

    internal ContactTerrainBandIndex Band(HashSet<int> faces)
    {
        if (_bands.TryGetValue(faces, out var band)) return band;
        band = new(evidence, [faces.ToArray()], tuning);
        _bands.Add(faces, band);
        return band;
    }
}
