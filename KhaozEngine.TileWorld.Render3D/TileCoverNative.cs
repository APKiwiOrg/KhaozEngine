using System;
using System.Buffers;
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
    // Grass at the usual spacing over one region. A short buffer reports what it needs.
    const int FirstPlants = 4096, FirstModels = 64, FirstText = 1024;

    /// <summary>False where only the managed build serves the region.</summary>
    internal static bool Serves(TileRendererLease lease, RegionCoord region, bool smoothNormals)
    {
        khaoz_producers_ground_cover_desc desc = Describe(lease, region, smoothNormals);
        desc.flags |= KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY;
        var buffers = new khaoz_producers_ground_cover_buffers
        {
            plant_stride = (uint)sizeof(khaoz_producers_cover_plant),
            model_stride = (uint)sizeof(khaoz_producers_cover_model),
        };
        khaoz_producers_ground_cover_result result = default;
        int status = khaoz_producers_ground_cover(lease.Token, &desc, &buffers, &result);
        GC.KeepAlive(lease);
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED) return false;
        Check(status);
        return true;
    }

    internal static GroundCoverBatch Build(TileRendererLease lease, RegionCoord region, bool smoothNormals)
    {
        khaoz_producers_ground_cover_desc desc = Describe(lease, region, smoothNormals);
        int plantCapacity = FirstPlants, modelCapacity = FirstModels, textCapacity = FirstText;
        while (true)
        {
            var plants = ArrayPool<khaoz_producers_cover_plant>.Shared.Rent(plantCapacity);
            var models = ArrayPool<khaoz_producers_cover_model>.Shared.Rent(modelCapacity);
            var text = ArrayPool<char>.Shared.Rent(textCapacity);
            try
            {
                khaoz_producers_ground_cover_result result = default;
                int status;
                fixed (khaoz_producers_cover_plant* plantPointer = plants)
                fixed (khaoz_producers_cover_model* modelPointer = models)
                fixed (char* textPointer = text)
                {
                    var buffers = new khaoz_producers_ground_cover_buffers
                    {
                        plants = plantPointer,
                        models = modelPointer,
                        text = (ushort*)textPointer,
                        plant_capacity = (uint)plantCapacity,
                        model_capacity = (uint)modelCapacity,
                        text_capacity = (uint)textCapacity,
                        plant_stride = (uint)sizeof(khaoz_producers_cover_plant),
                        model_stride = (uint)sizeof(khaoz_producers_cover_model),
                    };
                    status = khaoz_producers_ground_cover(lease.Token, &desc, &buffers, &result);
                }
                if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY
                    && (result.plant_count > (uint)plantCapacity || result.model_count > (uint)modelCapacity
                        || result.text_length > (uint)textCapacity))
                {
                    plantCapacity = Math.Max(plantCapacity, checked((int)result.plant_count));
                    modelCapacity = Math.Max(modelCapacity, checked((int)result.model_count));
                    textCapacity = Math.Max(textCapacity, checked((int)result.text_length));
                    continue;
                }
                Check(status);
                GC.KeepAlive(lease);
                return Batch(plants.AsSpan(0, (int)result.plant_count), models.AsSpan(0, (int)result.model_count),
                    text);
            }
            finally
            {
                ArrayPool<khaoz_producers_cover_plant>.Shared.Return(plants);
                ArrayPool<khaoz_producers_cover_model>.Shared.Return(models);
                ArrayPool<char>.Shared.Return(text);
            }
        }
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
        ReadOnlySpan<khaoz_producers_cover_model> models, char[] text)
    {
        var ids = new string[models.Length];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = new string(text, (int)models[i].offset, (int)models[i].length);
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
