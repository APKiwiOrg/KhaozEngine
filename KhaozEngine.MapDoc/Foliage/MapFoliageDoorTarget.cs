using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Support;

namespace KhaozEngine.MapDoc.Foliage;

internal struct MapFoliageDoorTarget
{
    readonly bool _keep;
    MapSupportBinding? _binding;
    MapSupportResult? _answer;

    // A replay must preserve transient demand and eviction order while scene preparation is admitted.
    public MapFoliageDoorTarget() =>
        _keep = MapSceneAdmission.Current is null && !CapacityDemandDiagnostics.IsObserved &&
            MapFoliageEvaluationWork.Current is not { EveryNeighbourForTests: true };

    internal MapSupportResult Read(MapPreparedFoliageSupport support, MapSupportBinding binding, float x, float z)
    {
        if (_keep && _binding == binding) return _answer!;
        if (MapFoliageEvaluationWork.Current is { } observed) observed.TargetQuestions++;
        var answer = support.Target(binding, x, z);
        if (_keep)
        {
            _binding = binding;
            _answer = answer;
        }
        return answer;
    }
}
