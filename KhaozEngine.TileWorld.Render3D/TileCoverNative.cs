using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Terrain;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.TileWorld;

/// <summary>Expands one region's ground cover in one native call over one leased version.</summary>
internal static unsafe class TileCoverNative
{
    /// <summary>False where only the managed build serves the region.</summary>
    internal static bool Serves(TileRendererLease lease, RegionCoord region, bool smoothNormals)
    {
        khaoz_producers_ground_cover_desc desc = Describe(lease, region, smoothNormals);
        desc.flags |= KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;
        khaoz_producers_ground_cover_result result = default;
        int status = khaoz_producers_ground_cover(lease.Token, &desc, &result);
        GC.KeepAlive(lease);
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED) return false;
        Check(status);
        return true;
    }

    internal static GroundCoverBatch Build(TileRendererLease lease, RegionCoord region, bool smoothNormals)
    {
        khaoz_producers_ground_cover_desc desc = Describe(lease, region, smoothNormals);
        khaoz_producers_ground_cover_result result = default;
        Check(khaoz_producers_ground_cover(lease.Token, &desc, &result));
        using var owner = new NativeProducerResult(result.token);
        GC.KeepAlive(lease);
        return Batch(owner.Rows(result.plants, result.plant_count), owner.Rows(result.models, result.model_count),
            owner.Rows((char*)result.text, result.text_length));
    }

    static khaoz_producers_ground_cover_desc Describe(TileRendererLease lease, RegionCoord region,
        bool smoothNormals) => new()
        {
            byte_size = (uint)sizeof(khaoz_producers_ground_cover_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
            context = TileNativeWriter.ContextOf(new khaoz_tiles_publication_info
            {
                lineage = lease.Lineage,
                binding = lease.Binding,
            }),
            rx = region.Rx,
            rz = region.Rz,
            flags = smoothNormals ? KHAOZ_PRODUCERS_GROUND_COVER_SMOOTH_NORMALS : 0u,
        };

    static GroundCoverBatch Batch(ReadOnlySpan<khaoz_producers_cover_plant> plants,
        ReadOnlySpan<khaoz_producers_text_range> models, ReadOnlySpan<char> text)
    {
        var ids = new string[models.Length];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = new string(text.Slice((int)models[i].offset, (int)models[i].count));
        var rows = new GroundCoverInstance[plants.Length];
        for (int i = 0; i < plants.Length; i++)
        {
            ref readonly khaoz_producers_cover_plant plant = ref plants[i];
            rows[i] = new GroundCoverInstance(ids[plant.model],
                Unsafe.ReadUnaligned<Vector3>(ref Unsafe.As<float, byte>(ref Unsafe.AsRef(in plant.position[0]))),
                Unsafe.ReadUnaligned<Matrix4x4>(ref Unsafe.As<float, byte>(ref Unsafe.AsRef(in plant.transform[0]))),
                plant.rank);
        }
        return new GroundCoverBatch(rows);
    }

    static void Check(int status)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK) return;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        throw new InvalidOperationException(NativeGpuApi.Message($"The native ground cover refused with status {status}"));
    }
}
