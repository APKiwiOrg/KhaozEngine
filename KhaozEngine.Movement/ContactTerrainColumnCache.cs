using System;
using System.Collections.Generic;

namespace KhaozEngine.Movement;

internal sealed class ContactTerrainColumnCache(PhysicsNavDescentEvidence evidence, NavAreaFilter areas)
{
    internal const int MaxObstaclesPerColumn = 32;
    internal const int MaxObstaclesPerPreparation = 1024;

    readonly Dictionary<(int X, int Z), ContactTerrainColumn> _columns = [];

    int _remainingObstacles = MaxObstaclesPerPreparation;

    internal int ObstacleLimit => Math.Min(MaxObstaclesPerColumn, _remainingObstacles);
    internal bool Contains(int x, int z) => _columns.ContainsKey((x, z));

    internal bool Certify(int x, int z, double lower, double upper, double bodyHeight,
        ContactTerrainHeightBand heightBand)
    {
        var key = (x, z);
        if (_columns.TryGetValue(key, out var column))
            return column.Allows(lower, upper, bodyHeight, heightBand);
        return ContactTerrainColumn.Certify(evidence, x, z, lower, upper, bodyHeight, areas, heightBand, this);
    }

    internal void Store(int x, int z, ContactTerrainColumn column, int obstacleCount)
    {
        _columns.Add((x, z), column);
        _remainingObstacles -= obstacleCount;
    }
}
