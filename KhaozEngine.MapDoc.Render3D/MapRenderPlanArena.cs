using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>One settled build charge covers the union of the plans that still have readers.</summary>
internal sealed class MapRenderPlanArena
{
    readonly MapRenderAdmission.CpuLease _charge;
    readonly Dictionary<MapRenderPlan, int> _readers = new();

    internal MapRenderPlanArena(MapRenderAdmission.CpuLease charge, IReadOnlyList<MapRenderPlan> plans)
    {
        _charge = charge;
        foreach (var plan in plans)
        {
            _readers.Add(plan, 1);
            plan.AttachArena(this);
        }
        if (plans.Count == 0) _charge.Dispose();
    }

    internal void Retain(MapRenderPlan plan)
    {
        lock (_readers) _readers[plan] = checked(_readers[plan] + 1);
    }

    internal void Release(MapRenderPlan plan)
    {
        lock (_readers)
        {
            int readers = _readers[plan] - 1;
            if (readers != 0) { _readers[plan] = readers; return; }
            _readers.Remove(plan);
            plan.DisposePayload();
            if (_readers.Count == 0) _charge.Dispose();
            else _charge.ReduceTo(MapRenderPreparationInventory.Bytes(_readers.Keys));
        }
    }
}
