using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Render3D;

internal static class MapRenderPlanReuse
{
    internal static Dictionary<MapSceneScope, string> Select(MapRenderSourceState? accepted, IReadOnlyList<MapRenderPlan> plans, MapRenderSourceState proposed)
    {
        var kept = new Dictionary<MapSceneScope, string>(ReferenceEqualityComparer.Instance);
        if (accepted is null || !CanKeep(accepted, proposed)) return kept;
        foreach (var scope in proposed.Windows)
        {
            string digest = scope.Digest;
            if (plans.Any(plan => CanBind(plan, scope, digest))) kept.TryAdd(scope, digest);
        }
        return kept;
    }

    static bool CanKeep(MapRenderSourceState accepted, MapRenderSourceState proposed) =>
        ReferenceEquals(accepted.Source, proposed.Source) &&
        accepted.Source.SourceGeneration == proposed.Source.SourceGeneration &&
        ReferenceEquals(accepted.Closure, proposed.Closure) &&
        ReferenceEquals(accepted.Extents, proposed.Extents) &&
        ReferenceEquals(accepted.Policy, proposed.Policy) &&
        accepted.DecodeLimits == proposed.DecodeLimits &&
        accepted.AssetLimits == proposed.AssetLimits &&
        accepted.MaxPreparedBytes == proposed.MaxPreparedBytes &&
        accepted.MaxPreparedFaces == proposed.MaxPreparedFaces &&
        proposed.Source.Data is { Directory: null, Surfaces: MapDocumentSurfaceSource } &&
        proposed.Source.Data.FoliageStorage?.IsPartial != true;

    static bool CanBind(MapRenderPlan plan, MapSceneScope scope, string scopeDigest) =>
        plan.Key.ScopeDigest == scopeDigest &&
        scope.Surfaces is { SharedBudget: null, SceneAdmission: null, DiscoverySurfaces: null } &&
        plan.FoliageCacheRevision == MapFoliageRenderCache.For(plan.FoliageContext).Revision;
}
