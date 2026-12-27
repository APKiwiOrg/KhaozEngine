using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.MapDoc.Render3D;

internal sealed class MapRenderPlanBinding(MapResourceStamp stamp, IReadOnlyList<MapPreparedResource> payload) :
    IMapDrawSink, IReadOnlyList<MapPreparedResource>
{
    internal const long ViewBytes = 1024;
    internal IMapDrawSink? Target { get; set; }

    internal MapResourceReference Reference(MapResourceReference resource) => resource with { Stamp = stamp };
    public int Count => payload.Count;
    public MapPreparedResource this[int index] => Bind(payload[index]);
    public IEnumerator<MapPreparedResource> GetEnumerator()
    {
        foreach (var resource in payload) yield return Bind(resource);
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal MapPreparedResource Bind(MapPreparedResource resource) => resource with
    {
        Reference = Reference(resource.Reference),
        Payload = resource.Payload is MapFoliageResource foliage ? foliage.WithModels(foliage.Models.Select(model =>
            new MapFoliageModelBinding(model.ModelId, model.Parts.Select(Reference).ToArray(), model.Motion, model.CastShadows)).ToArray())
            : resource.Payload
    };

    internal static long Bytes(MapRenderPlan plan)
    {
        var resources = plan.PayloadResources;
        long bytes = checked(ViewBytes + 128L * resources.Count);
        for (int i = 0; i < resources.Count; i++)
        {
            var resource = resources[i];
            if (resource.Payload is MapFoliageResource foliage)
                for (int j = 0; j < foliage.Models.Count; j++)
                    bytes = checked(bytes + 192L + 64L * foliage.Models[j].Parts.Count);
        }
        return bytes;
    }

    void IMapDrawSink.Register(MapPreparedResource resource) => Target!.Register(Bind(resource));
    void IMapDrawSink.Write(in MapDrawRecord draw) => Target!.Write(draw with { Resource = Reference(draw.Resource) });
}

public sealed partial class MapRenderPlan
{
    MapRenderPlanArena? _arena;
    MapRenderPlan? _payload;
    MapRenderPlanBinding? _binding;
    MapRenderAdmission.CpuLease? _bindingCharge;
    internal IReadOnlyList<MapPreparedResource>? BindingRowsForTests => _binding is null ? null : _resources;
    internal long FoliageCacheRevision { get; private set; }
    internal void AttachArena(MapRenderPlanArena arena) => _arena = arena;

    internal MapRenderPlan Bind(long epoch, MapRenderAdmission.CpuLease charge)
    {
        var payload = _payload ?? this;
        var key = Key with { Generation = epoch };
        var binding = new MapRenderPlanBinding(key, payload._resources);
        var view = new MapRenderPlan(key, Scene, Input, Routing, Inventory, FoliageContext, PreparationBytes,
            binding.ToArray(), _lights, PresentationGeometry, RoofEvaluation, RoofIndices)
        {
            _arena = _arena, _payload = payload, _binding = binding, _bindingCharge = charge,
            FoliageCacheRevision = FoliageCacheRevision, PreparationOwnership = PreparationOwnership
        };
        _arena!.Retain(payload);
        return view;
    }

    internal MapResourceReference BoundReference(MapResourceReference resource) => _binding?.Reference(resource) ?? resource;
    internal IReadOnlyList<MapPreparedResource> PayloadResources => (_payload ?? this)._resources;
    internal MapPreparedResource BindResource(MapPreparedResource resource) => _binding?.Bind(resource) ?? resource;

    internal void ReleaseBindingRows()
    {
        if (_bindingCharge is null || _resources.Length == 0) return;
        foreach (var resource in _resources)
            if (resource.Payload is MapFoliageResource foliage) foliage.ReleaseResident();
        _resources = [];
        _bindingCharge.ReduceTo(MapRenderPlanBinding.ViewBytes);
    }

    internal void AcceptClusters()
    {
        if (_payload is null) Inventory.Placements.AcceptPublishedClusters();
    }
}
