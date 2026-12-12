using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal unsafe ref struct TerrainNativeRead(TerrainStoreHandle.BorrowedToken version, ITerrainFeature[] features,
    TerrainSculpt? sculpt, bool requiresManaged)
{
    private TerrainStoreHandle.BorrowedToken _version = version;

    internal readonly ulong Lease => _version.Token;
    internal ITerrainFeature[] Features { get; } = features;
    internal TerrainSculpt? Sculpt { get; } = sculpt;
    internal bool RequiresManaged { get; } = requiresManaged;

    internal readonly khaoz_terrain_field_sample Sample(float x, float z, khaoz_terrain_field_channels channels)
    {
        khaoz_terrain_field_sample sample;
        TerrainNativeView.Check(khaoz_terrain_sample_field_lease(Lease, x, z, (uint)channels, &sample));
        return sample;
    }

    internal readonly khaoz_terrain_ground_sample Ground(float x, float z, float slope,
        khaoz_terrain_ground_channels channels)
    {
        khaoz_terrain_ground_sample sample;
        TerrainNativeView.Check(khaoz_terrain_ground_lease(Lease, x, z, slope, (uint)channels, &sample));
        return sample;
    }

    internal readonly bool Raycast(Vector3 origin, Vector3 direction, float maxDistance,
        out Vector3 hit, float step, int bisectIterations)
    {
        var desc = new khaoz_terrain_ray_desc
        {
            byte_size = (uint)sizeof(khaoz_terrain_ray_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
            origin = TerrainNativeView.ToNative(origin),
            direction = TerrainNativeView.ToNative(direction),
            max_distance = maxDistance,
            step = step,
            bisect_iterations = bisectIterations,
        };
        khaoz_terrain_ray_hit result;
        TerrainNativeView.Check(khaoz_terrain_raycast_lease(Lease, &desc, &result));
        hit = TerrainNativeView.ToManaged(result.position);
        return result.hit != 0;
    }

    public void Dispose() => _version.Dispose();
}
