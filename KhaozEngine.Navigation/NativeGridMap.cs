using System;
using System.Collections.Generic;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>Hands the grids of a space to the native search, which copies them.</summary>
internal static unsafe class NativeGridMap
{
    /// <summary>A plain map without a graph, a guarded one with it.</summary>
    internal static NavNativeHandle Create(NavSpace space, NavTraversalGraph? traversal, float hopCostCells)
    {
        khaoz_nav_link[] links = Links(space, traversal?.Links ?? space.Links, hopCostCells);
        using var layers = new NavNativeLayers(space.Layers, traversal?.Layers);
        fixed (khaoz_nav_link* first = links)
        {
            var desc = new khaoz_nav_map_desc
            {
                byte_size = (uint)sizeof(khaoz_nav_map_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                layers = layers.First,
                links = first,
                // A radius of zero lists every open cell of a goal's square, and each question brings its own.
                body = new() { radius = traversal?.AgentRadius ?? 0f, height = traversal?.AgentHeight ?? 0f },
                layer_count = (uint)layers.Count,
                link_count = (uint)links.Length,
            };
            return NavNativeHandle.CreateMap(&desc, layers.Bytes + (long)links.Length * sizeof(khaoz_nav_link));
        }
    }

    private static khaoz_nav_link[] Links(NavSpace space, IReadOnlyList<NavLink> links, float hopCostCells)
    {
        bool shared = PlannerSpatialBound.SharedFrame(space.Layers);
        var result = new khaoz_nav_link[links.Count];
        for (int i = 0; i < result.Length; i++)
        {
            NavLink link = links[i];
            float cost = PlannerLinkPrices.Cost(space, link, PlannerSpatialBound.Span(space.Layers, shared, link), hopCostCells);
            result[i] = new()
            {
                from_layer = link.FromLayer,
                from_x = link.FromX,
                from_z = link.FromZ,
                to_layer = link.ToLayer,
                to_x = link.ToX,
                to_z = link.ToZ,
                // A price that is not a number closes a link like one that is infinite.
                cost = float.IsNaN(cost) ? float.PositiveInfinity : cost,
                kind = (byte)link.Kind,
            };
        }
        return result;
    }
}
