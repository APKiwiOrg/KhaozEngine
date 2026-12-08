using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain;

internal sealed unsafe class TerrainNativeView
{
    private readonly object _writer = new();
    private readonly TerrainNativeConfiguration _config;
    private volatile PublishedState _state;

    private sealed record PublishedState(TerrainNativeConfiguration.Publication Configuration,
        TerrainSculpt? Sculpt, TerrainSculpt? NativeSculpt);

    internal TerrainNativeView(TerrainConfig config, TerrainSculpt? sculpt)
    {
        _config = new(config);
        Handle = TerrainDocumentHandle.Create();
        try
        {
            using var document = Handle.Borrow();
            _state = new(_config.Synchronize(document.Token, null), null, null);
            SetSculpt(sculpt);
        }
        catch
        {
            Handle.Dispose();
            throw;
        }
    }

    internal TerrainDocumentHandle Handle { get; }

    internal void SetSculpt(TerrainSculpt? sculpt, Action? beforePublication = null)
    {
        TerrainSculpt? next = sculpt is { IsEmpty: false } ? sculpt : null;
        if (ReferenceEquals(_state.Sculpt, next))
            return;

        lock (_writer)
        {
            PublishedState state = _state;
            if (ReferenceEquals(state.Sculpt, next))
                return;

            beforePublication?.Invoke();
            TerrainSculpt? nativeSculpt = state.NativeSculpt;
            // Keep the last valid native version when a legacy tile must fail on managed lookup.
            if (next?.HasUninitializedTiles != true)
            {
                using var document = Handle.Borrow();
                TerrainNativeSculptPatch.Publish(document.Token, nativeSculpt, next);
                nativeSculpt = next;
            }

            _state = state with { Sculpt = next, NativeSculpt = nativeSculpt };
        }
    }

    internal bool Prepare(ulong token, out TerrainSculpt? sculpt)
    {
        PublishedState state = _state;
        if (!_config.IsCurrent(state.Configuration))
        {
            lock (_writer)
            {
                state = _state;
                var configuration = _config.Synchronize(token, state.Configuration);
                if (!ReferenceEquals(configuration, state.Configuration))
                    _state = state = state with { Configuration = configuration };
            }
        }

        sculpt = state.Sculpt;
        return state.Configuration.HasExtensions || !ReferenceEquals(sculpt, state.NativeSculpt);
    }

    internal khaoz_terrain_field_sample Sample(float x, float z, khaoz_terrain_field_channels channels)
    {
        using var document = Handle.Borrow();
        Prepare(document.Token, out _);
        return Sample(document.Token, x, z, channels);
    }

    internal static khaoz_terrain_field_sample Sample(ulong token, float x, float z, khaoz_terrain_field_channels channels)
    {
        khaoz_terrain_field_sample sample;
        Check(khaoz_terrain_sample_field(token, x, z, (uint)channels, &sample));
        return sample;
    }

    internal static khaoz_terrain_ground_sample Ground(ulong token, float x, float z, float slope,
        khaoz_terrain_ground_channels channels)
    {
        khaoz_terrain_ground_sample sample;
        Check(khaoz_terrain_ground(token, x, z, slope, (uint)channels, &sample));
        return sample;
    }

    internal static bool Raycast(ulong token, Vector3 origin, Vector3 direction, float maxDistance,
        out Vector3 hit, float step, int bisectIterations)
    {
        var desc = new khaoz_terrain_ray_desc
        {
            byte_size = (uint)sizeof(khaoz_terrain_ray_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
            origin = ToNative(origin),
            direction = ToNative(direction),
            max_distance = maxDistance,
            step = step,
            bisect_iterations = bisectIterations,
        };
        khaoz_terrain_ray_hit result;
        Check(khaoz_terrain_raycast(token, &desc, &result));
        hit = ToManaged(result.position);
        return result.hit != 0;
    }

    internal static ulong Lease(ulong document)
    {
        khaoz_worldstore_lease_info info;
        Check(khaoz_worldstore_lease_current(document, &info));
        return info.lease;
    }

    internal static khaoz_terrain_vec3 ToNative(Vector3 value) => new() { x = value.X, y = value.Y, z = value.Z };

    internal static Vector3 ToManaged(khaoz_terrain_vec3 value) => new(value.x, value.y, value.z);

    internal static void Check(int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"Native terrain operation returned {(khaoz_status_code)status}.");
    }
}
