using System.Collections.Generic;

namespace KhaozEngine.Movement;

internal sealed class ContactTerrainColumnCache(PhysicsNavDescentEvidence evidence, NavAreaFilter areas)
{
    readonly Dictionary<(int X, int Z), ContactTerrainColumn> _columns = [];

    internal bool Certify(int x, int z, double lower, double upper, double bodyHeight,
        ContactTerrainHeightBand heightBand)
    {
        var key = (x, z);
        if (_columns.TryGetValue(key, out var column))
            return column.Allows(lower, upper, bodyHeight, heightBand);
        return ContactTerrainColumn.Certify(evidence, x, z, lower, upper, bodyHeight, areas, heightBand, this);
    }

    internal void Store(int x, int z, ContactTerrainColumn column) => _columns.Add((x, z), column);
}
