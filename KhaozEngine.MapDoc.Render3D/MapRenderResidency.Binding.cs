using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.MapDoc.Render3D;

public sealed partial class MapRenderResidency
{
    MapRenderPlan[] BindPlans(Pending pending, List<(MapRenderPlan? Fresh, string Digest)> ordered,
        List<MapRenderPlan> fresh, MapRenderAdmission.CpuLease lease, MapRenderBuildCharge charge)
    {
        var bound = new MapRenderPlan[ordered.Count];
        lock (_gate)
        {
            Fence(pending);
            try
            {
                for (int i = 0; i < bound.Length; i++)
                {
                    var (plan, digest) = ordered[i];
                    if (plan is not null) { bound[i] = plan; continue; }
                    var accepted = AcceptedPlans.First(p => p.Key.ScopeDigest == digest);
                    var bindingCharge = charge.Bind(MapRenderPlanBinding.Bytes(accepted));
                    try { bound[i] = accepted.Bind(pending.Epoch, bindingCharge); }
                    catch { bindingCharge.Dispose(); throw; }
                }
                _ = new MapRenderPlanArena(lease, fresh);
                return bound;
            }
            catch
            {
                for (int i = 0; i < bound.Length; i++)
                    if (ordered[i].Fresh is null) bound[i]?.Dispose();
                throw;
            }
        }
    }
}
