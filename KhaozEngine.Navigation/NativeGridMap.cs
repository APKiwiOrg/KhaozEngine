using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>The native maps of grids without columns, one for each space or graph and hop price.</summary>
internal static unsafe class NativeGridMap
{
    // A map lives as long as its space or graph, so one more planner over the same grids copies nothing.
    private static readonly ConditionalWeakTable<object, Dictionary<float, NavNativeHandle>> Maps = [];

    /// <summary>A plain map without a graph, a guarded one with it.</summary>
    internal static NavNativeHandle For(NavSpace space, NavTraversalGraph? traversal, float hopCostCells)
    {
        Dictionary<float, NavNativeHandle> prices = Maps.GetOrCreateValue((object?)traversal ?? space);
        lock (prices)
        {
            if (!prices.TryGetValue(hopCostCells, out NavNativeHandle? map))
                prices.Add(hopCostCells, map = Create(space, traversal, hopCostCells));
            return map;
        }
    }

    private static NavNativeHandle Create(NavSpace space, NavTraversalGraph? traversal, float hopCostCells)
    {
        foreach (NavGrid grid in space.Layers)
            if (!float.IsFinite(grid.CellSize) || !float.IsFinite(grid.OriginX) || !float.IsFinite(grid.OriginZ))
                throw new ArgumentException("Every grid needs a finite cell size and origin.", nameof(space));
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
        var prices = new PlannerLinkPrices(space, hopCostCells);
        var result = new khaoz_nav_link[links.Count];
        for (int i = 0; i < result.Length; i++)
        {
            NavLink link = links[i];
            if (link.Kind is not (NavLinkKind.Stair or NavLinkKind.Hop or NavLinkKind.Drop))
                throw new ArgumentException($"Link {i} has the unknown kind {link.Kind}.", nameof(space));
            float cost = prices.Cost(link);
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
