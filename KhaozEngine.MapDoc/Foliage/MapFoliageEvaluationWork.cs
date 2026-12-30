using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Foliage;

internal sealed class MapFoliageEvaluationWork
{
    [ThreadStatic] static MapFoliageEvaluationWork? t_current;
    internal static MapFoliageEvaluationWork? Current => t_current;

    internal bool EveryNeighbourForTests { get; init; }
    internal bool EveryPrismForTests { get; init; }
    internal bool EveryCellForTests { get; init; }
    internal bool EveryPaintPatchForTests { get; init; }
    internal MapFoliageClearanceWork? ClearanceForTests { get; init; }
    internal int PaintCompiles;
    internal int AskedPoints;
    internal int Selections;
    internal int PolygonCompiles;
    internal int CellHits;
    internal long DoorCandidates;
    internal int TargetQuestions;
    internal Dictionary<MapFoliageCellCheck, int> CellChecks { get; } = new();
    internal HashSet<(MapFoliageSupportGrid Grid, long X, long Z)> Neighbours { get; } = new();

    internal IDisposable ObserveForTests() => new Observation(this);

    sealed class Observation(MapFoliageEvaluationWork current) : IDisposable
    {
        readonly MapFoliageEvaluationWork? _previous = Set(current);

        static MapFoliageEvaluationWork? Set(MapFoliageEvaluationWork current)
        {
            var previous = t_current;
            t_current = current;
            return previous;
        }

        public void Dispose() => t_current = _previous;
    }
}
