using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal static unsafe class TerrainNativeScatter
{
    internal static IReadOnlyList<PropPlacement> Generate(TerrainField field, ScatterConfig config, RectArea area)
    {
        using var document = field.View.Handle.Borrow();
        if (field.View.Prepare(document.Token, out _) || RequiresManagedAreas(config))
            return TerrainManagedExtensions.Generate(field, config, area);

        var rows = new TerrainScatterRows();
        var biomes = new khaoz_terrain_biome_rule[config.Biomes.Length];
        for (int i = 0; i < biomes.Length; i++)
        {
            BiomeScatterRule rule = config.Biomes[i];
            biomes[i] = new()
            {
                biome = (byte)rule.Biome,
                density = rule.Density,
                kind_offset = rows.AddKinds(rule.Kinds),
                kind_count = (uint)rule.Kinds.Length,
            };
        }

        var exclusions = new uint[config.Exclusions.Length];
        for (int i = 0; i < exclusions.Length; i++)
            exclusions[i] = rows.AddArea(config.Exclusions[i]);

        var overrides = new List<khaoz_terrain_scatter_override>();
        foreach (ScatterOverride rule in config.Overrides)
        {
            if (rule.Area is not { } region)
                continue;
            overrides.Add(new()
            {
                area_index = rows.AddArea(region),
                density_multiplier = rule.DensityMultiplier,
                kind_offset = rows.AddKinds(rule.Kinds),
                kind_count = (uint)(rule.Kinds?.Length ?? 0),
            });
        }

        fixed (khaoz_terrain_biome_rule* biomePointer = biomes)
        fixed (khaoz_terrain_prop_kind* kindPointer = CollectionsMarshal.AsSpan(rows.Kinds))
        fixed (khaoz_terrain_area* areaPointer = CollectionsMarshal.AsSpan(rows.Areas))
        fixed (khaoz_terrain_point* pointPointer = CollectionsMarshal.AsSpan(rows.Points))
        fixed (uint* exclusionPointer = exclusions)
        fixed (khaoz_terrain_scatter_override* overridePointer = CollectionsMarshal.AsSpan(overrides))
        {
            var desc = new khaoz_terrain_scatter_desc
            {
                byte_size = (uint)sizeof(khaoz_terrain_scatter_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                seed = config.Seed,
                cell_size = config.CellSize,
                jitter = config.Jitter,
                clearing_radius = config.ClearingRadius,
                clearing_center_x = config.ClearingCenter.X,
                clearing_center_z = config.ClearingCenter.Y,
                scale_min = config.ScaleMin,
                scale_max = config.ScaleMax,
                max_height = config.MaxHeight.GetValueOrDefault(),
                has_max_height = config.MaxHeight.HasValue ? (byte)1 : (byte)0,
                min_x = area.MinX,
                min_z = area.MinZ,
                max_x = area.MaxX,
                max_z = area.MaxZ,
                biomes = biomePointer,
                biome_count = (uint)biomes.Length,
                kinds = kindPointer,
                kind_count = (uint)rows.Kinds.Count,
                areas = areaPointer,
                area_count = (uint)rows.Areas.Count,
                points = pointPointer,
                point_count = (uint)rows.Points.Count,
                exclusions = exclusionPointer,
                exclusion_count = (uint)exclusions.Length,
                overrides = overridePointer,
                override_count = (uint)overrides.Count,
            };
            return Read(document.Token, &desc, rows, &khaoz_terrain_scatter);
        }
    }

    internal static IReadOnlyList<PropPlacement> GenerateCompanions(TerrainField field,
        IReadOnlyList<PropPlacement> hosts, CompanionConfig config)
    {
        if (config.Kinds.Length == 0 || config.CountMax < config.CountMin)
            return new List<PropPlacement>();

        if (hosts is not PropPlacement[] && hosts.GetType() != typeof(List<PropPlacement>))
            return TerrainManagedExtensions.GenerateCompanions(field, hosts, config);

        using var document = field.View.Handle.Borrow();
        if (field.View.Prepare(document.Token, out _) || config.HostKinds is null)
            return TerrainManagedExtensions.GenerateCompanions(field, hosts, config);

        var rows = new TerrainScatterRows();
        var nativeHosts = new khaoz_terrain_placement[hosts.Count];
        for (int i = 0; i < nativeHosts.Length; i++)
            nativeHosts[i] = rows.Describe(hosts[i]);

        var hostIds = new uint[config.HostKinds.Length];
        for (int i = 0; i < hostIds.Length; i++)
            hostIds[i] = rows.Intern(config.HostKinds[i]);
        rows.AddKinds(config.Kinds);

        fixed (khaoz_terrain_placement* hostPointer = nativeHosts)
        fixed (uint* idPointer = hostIds)
        fixed (khaoz_terrain_prop_kind* kindPointer = CollectionsMarshal.AsSpan(rows.Kinds))
        {
            var desc = new khaoz_terrain_companion_desc
            {
                byte_size = (uint)sizeof(khaoz_terrain_companion_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
                seed = config.Seed,
                count_min = config.CountMin,
                count_max = config.CountMax,
                radius_min = config.RadiusMin,
                radius_max = config.RadiusMax,
                scale_min = config.ScaleMin,
                scale_max = config.ScaleMax,
                max_height = config.MaxHeight.GetValueOrDefault(),
                has_max_height = config.MaxHeight.HasValue ? (byte)1 : (byte)0,
                hosts = hostPointer,
                host_count = (uint)nativeHosts.Length,
                host_ids = idPointer,
                host_id_count = (uint)hostIds.Length,
                kinds = kindPointer,
                kind_count = (uint)rows.Kinds.Count,
            };
            return Read(document.Token, &desc, rows, &khaoz_terrain_scatter_companions);
        }
    }

    private static List<PropPlacement> Read<T>(ulong document, T* desc, TerrainScatterRows rows,
        delegate* managed<ulong, T*, khaoz_terrain_placement*, uint, khaoz_worldstore_change_counts*, int> query)
        where T : unmanaged
    {
        ulong lease = TerrainNativeView.Lease(document);
        try
        {
            khaoz_worldstore_change_counts counts;
            int status = query(lease, desc, null, 0, &counts);
            if (status != (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
            {
                TerrainNativeView.Check(status);
                return new List<PropPlacement>();
            }

            var placements = new khaoz_terrain_placement[checked((int)counts.required)];
            fixed (khaoz_terrain_placement* output = placements)
                TerrainNativeView.Check(query(lease, desc, output, (uint)placements.Length, &counts));
            return rows.Decode(placements.AsSpan(0, (int)counts.written));
        }
        finally
        {
            khaoz_worldstore_release_lease(lease);
        }
    }

    private static bool RequiresManagedAreas(ScatterConfig config)
    {
        return config.Biomes is null || config.Exclusions is null || config.Overrides is null ||
            Array.Exists(config.Biomes, static rule => rule is null || rule.Kinds is null) ||
            Array.Exists(config.Exclusions, static area => !TerrainScatterRows.IsBuiltIn(area)) ||
            Array.Exists(config.Overrides, static rule =>
                rule is null || (rule.Area is not null && !TerrainScatterRows.IsBuiltIn(rule.Area)));
    }
}
