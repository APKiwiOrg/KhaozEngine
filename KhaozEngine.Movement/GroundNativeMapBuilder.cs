using System;
using System.Collections.Generic;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Movement;

/// <summary>Hands one baked profile to the native search, which copies it.</summary>
internal static unsafe class GroundNativeMapBuilder
{
    internal static NavNativeHandle Create(GroundNavigation navigation)
    {
        if (navigation.AllowTerrainDescents && navigation.Terrain is null)
            throw new InvalidOperationException("Terrain facts must be attached before the first ground question.");
        var links = Links(navigation);
        var footprint = navigation.Footprint;
        var columns = footprint.Columns;
        var options = columns.Options;
        using var layers = new NavNativeLayers(navigation.Space.Layers, navigation.Graph.Layers);
        fixed (int* starts = columns.Starts)
        fixed (PhysicsNavSurface* surfaces = columns.Surfaces)
        fixed (khaoz_nav_link* first = links)
        {
            var desc = new khaoz_nav_map_desc
            {
                byte_size = (uint)sizeof(khaoz_nav_map_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                layers = layers.First,
                links = first,
                columns = new()
                {
                    starts = (uint*)starts,
                    surfaces = (khaoz_nav_surface*)surfaces,
                    width = columns.Width,
                    height = columns.Height,
                    min_x = options.MinX,
                    min_z = options.MinZ,
                    max_x = options.MaxX,
                    max_z = options.MaxZ,
                    cell_size = options.CellSize,
                },
                body = Body(navigation),
                layer_count = (uint)layers.Count,
                link_count = (uint)links.Length,
            };
            long bytes = layers.Bytes + (long)columns.Starts.Length * sizeof(int) +
                (long)columns.Surfaces.Length * sizeof(PhysicsNavSurface) + (long)links.Length * sizeof(khaoz_nav_link);
            var view = NavNativeHandle.CreateMap(&desc, bytes);
            GC.KeepAlive(navigation);
            return view;
        }
    }

    internal static khaoz_nav_body Body(GroundNavigation navigation)
    {
        var footprint = navigation.Footprint;
        return new()
        {
            radius = footprint.Radius,
            height = footprint.Height,
            surface_reach = footprint.SurfaceReach,
            step = navigation.StepHeight,
            required_areas = footprint.Areas.Required,
            excluded_areas = footprint.Areas.Excluded | footprint.ExcludedAreas,
            checks_headroom = footprint.ChecksHeadroom ? (byte)1 : (byte)0,
        };
    }

    /// <summary>The accepted links in graph order with their prices and the areas of their terrain shells.</summary>
    internal static khaoz_nav_link[] Links(GroundNavigation navigation)
    {
        var space = navigation.Space;
        bool shared = PlannerSpatialBound.SharedFrame(space.Layers);
        var graph = navigation.Graph.Links;
        var result = new khaoz_nav_link[graph.Count];
        var terrain = navigation.Terrain;
        uint known = terrain is null ? 0 : KnownAreas(navigation.Footprint.Columns, terrain.Evidence);
        var views = new NavAreaFootprint[32];
        var shells = new Dictionary<NavLink, uint>();
        for (int i = 0; i < result.Length; i++)
        {
            NavLink link = graph[i];
            ref khaoz_nav_link target = ref result[i];
            target.from_layer = link.FromLayer;
            target.from_x = link.FromX;
            target.from_z = link.FromZ;
            target.to_layer = link.ToLayer;
            target.to_x = link.ToX;
            target.to_z = link.ToZ;
            target.cost = PlannerLinkPrices.Cost(space, link, PlannerSpatialBound.Span(space.Layers, shared, link));
            target.kind = (byte)link.Kind;
            // The exclusion rule looks a terrain drop up by its cells alone, whatever the kind of this link.
            NavLink drop = link with { Kind = NavLinkKind.Drop };
            if (terrain is null || terrain.Route(drop) != ContactDropRoute.Terrain) continue;
            if (!shells.TryGetValue(drop, out uint denied))
                shells.Add(drop, denied = ContactTerrainAreaExclusions.DeniedAreas(
                    navigation, terrain.Evidence, drop, known, views));
            target.terrain = 1;
            target.areas = denied;
        }
        return result;
    }

    private static uint KnownAreas(PhysicsNavColumns columns, PhysicsNavDescentEvidence evidence)
    {
        uint areas = 0;
        foreach (PhysicsNavSurface surface in columns.Surfaces) areas |= surface.Areas;
        for (int z = 0; z < evidence.Height; z++)
            for (int x = 0; x < evidence.Width; x++)
                if (evidence.StoredCoverage(x, z) != DescentCoverage.Excluded)
                    foreach (DescentColumnFace entry in evidence.Column(x, z)) areas |= entry.Areas;
        return areas;
    }
}
