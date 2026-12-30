using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_producers_foliage_mesh_state;
using static KhaozEngine.Native.Interop.khaoz_producers_foliage_patch_flags;
using static KhaozEngine.Native.Interop.khaoz_producers_foliage_reason;

namespace KhaozEngine.Render3D.Internal;

/// <summary>What foliage needs of one mesh. Instances of a mesh without bounds are left out.</summary>
internal readonly record struct FoliageMeshFacts(MeshBounds? Bounds, float AlphaCutoff = 0, long Order = 0,
    bool Unusable = false);

internal sealed class FoliagePatchLayout
{
    internal FoliageInstance[] Instances { get; }
    internal FoliagePatch[] Patches { get; }
    internal int[] InputOrder { get; }

    FoliagePatchLayout(FoliageInstance[] instances, FoliagePatch[] patches, int[] inputOrder)
    {
        Instances = instances;
        Patches = patches; InputOrder = inputOrder;
    }

    internal static FoliagePatchLayout Build(ReadOnlySpan<FoliageInstance> instances,
        Func<MeshHandle, MeshBounds?> boundsForMesh, float patchSize = 8f, RenderAnchor? anchor = null,
        ReadOnlySpan<Vector2> absoluteRoots = default, Func<MeshHandle, long>? meshOrder = null)
    {
        ArgumentNullException.ThrowIfNull(boundsForMesh);
        return BuildPacked(instances, mesh => boundsForMesh(mesh) is { } bounds
            ? new FoliageMeshFacts(bounds, Order: meshOrder?.Invoke(mesh) ?? mesh.Index)
            : default, out _, patchSize, anchor, absoluteRoots);
    }

    /// <summary>Lays the instances out in one native call, which also packs them for the vertex stream.</summary>
    internal static unsafe FoliagePatchLayout BuildPacked(ReadOnlySpan<FoliageInstance> instances,
        Func<MeshHandle, FoliageMeshFacts> meshFacts, out ModelRenderer.FoliageInstanceData[] packed,
        float patchSize = 8f, RenderAnchor? anchor = null, ReadOnlySpan<Vector2> absoluteRoots = default)
    {
        ArgumentNullException.ThrowIfNull(meshFacts);
        if (!float.IsFinite(patchSize) || patchSize <= 0f)
            throw new ArgumentOutOfRangeException(nameof(patchSize), "Foliage patch size must be finite and positive.");
        int count = instances.Length;
        if (!absoluteRoots.IsEmpty && absoluteRoots.Length < count)
            throw new ArgumentException("Foliage roots must cover every instance.", nameof(absoluteRoots));

        var handles = new List<MeshHandle>();
        var meshes = new List<khaoz_producers_foliage_mesh>();
        khaoz_producers_foliage_instance[] rows = ArrayPool<khaoz_producers_foliage_instance>.Shared.Rent(count);
        khaoz_producers_foliage_patch[] found = ArrayPool<khaoz_producers_foliage_patch>.Shared.Rent(count);
        try
        {
            Describe(instances, meshFacts, rows, meshes, handles);
            var order = new int[count];
            packed = new ModelRenderer.FoliageInstanceData[count];
            khaoz_producers_foliage_result result;
            khaoz_producers_foliage_refusal refusal = default;
            int status;
            fixed (khaoz_producers_foliage_instance* instanceRows = rows)
            fixed (khaoz_producers_foliage_mesh* meshRows = CollectionsMarshal.AsSpan(meshes))
            fixed (Vector2* roots = absoluteRoots)
            fixed (ModelRenderer.FoliageInstanceData* packedRows = packed)
            fixed (int* orderRows = order)
            fixed (khaoz_producers_foliage_patch* patchRows = found)
            {
                var desc = new khaoz_producers_foliage_desc
                {
                    byte_size = (uint)sizeof(khaoz_producers_foliage_desc),
                    abi_version = KHAOZ_NATIVE_ABI_VERSION,
                    anchor_x = anchor?.X ?? 0,
                    anchor_z = anchor?.Z ?? 0,
                    patch_size = patchSize,
                    instance_count = (uint)count,
                    instance_stride = (uint)sizeof(khaoz_producers_foliage_instance),
                    mesh_count = (uint)meshes.Count,
                    mesh_stride = (uint)sizeof(khaoz_producers_foliage_mesh),
                    instances = instanceRows,
                    meshes = meshRows,
                    roots = (float*)roots,
                };
                var buffers = new khaoz_producers_foliage_buffers
                {
                    packed = (khaoz_producers_foliage_packed*)packedRows,
                    input_order = (uint*)orderRows,
                    patches = patchRows,
                    instance_capacity = (uint)count,
                    patch_capacity = (uint)count,
                    instance_stride = (uint)sizeof(ModelRenderer.FoliageInstanceData),
                    patch_stride = (uint)sizeof(khaoz_producers_foliage_patch),
                };
                status = khaoz_producers_foliage_patches(&desc, &buffers, &result, &refusal);
            }
            if (status != (int)khaoz_status_code.KHAOZ_OK) throw Refused(status, refusal);

            int kept = (int)result.instance_count;
            if (kept != count)
            {
                Array.Resize(ref order, kept);
                Array.Resize(ref packed, kept);
            }
            var ordered = new FoliageInstance[kept];
            for (int i = 0; i < kept; i++) ordered[i] = instances[order[i]];
            var patches = new FoliagePatch[(int)result.patch_count];
            for (int i = 0; i < patches.Length; i++) patches[i] = Patch(found[i], handles);
            return new FoliagePatchLayout(ordered, patches, order);
        }
        finally
        {
            ArrayPool<khaoz_producers_foliage_instance>.Shared.Return(rows);
            ArrayPool<khaoz_producers_foliage_patch>.Shared.Return(found);
        }
    }

    static void Describe(ReadOnlySpan<FoliageInstance> instances, Func<MeshHandle, FoliageMeshFacts> meshFacts,
        khaoz_producers_foliage_instance[] rows, List<khaoz_producers_foliage_mesh> meshes, List<MeshHandle> handles)
    {
        var table = new Dictionary<(int, int), uint>();
        for (int i = 0; i < instances.Length; i++)
        {
            ref readonly FoliageInstance instance = ref instances[i];
            var key = (instance.Mesh.Index, instance.Mesh.Generation);
            if (!table.TryGetValue(key, out uint mesh))
            {
                mesh = (uint)meshes.Count;
                table.Add(key, mesh);
                handles.Add(instance.Mesh);
                meshes.Add(Row(instance.Mesh, meshFacts(instance.Mesh)));
            }
            ref khaoz_producers_foliage_instance row = ref rows[i];
            row = new() { rank = instance.ThinningRank, mesh = mesh, casts_shadows = instance.CastsShadows ? 1u : 0u };
            MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)row.transform), instance.Transform);
            MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)row.motion), instance.Motion.ToVector4());
        }
    }

    static khaoz_producers_foliage_mesh Row(MeshHandle handle, in FoliageMeshFacts facts)
    {
        var row = new khaoz_producers_foliage_mesh
        {
            order = facts.Order,
            index = handle.Index,
            generation = handle.Generation,
            alpha_cutoff = facts.AlphaCutoff,
            state = (uint)(facts.Unusable ? KHAOZ_PRODUCERS_FOLIAGE_MESH_UNUSABLE
                : facts.Bounds is null ? KHAOZ_PRODUCERS_FOLIAGE_MESH_ABSENT
                : KHAOZ_PRODUCERS_FOLIAGE_MESH_PRESENT),
        };
        if (facts.Bounds is { } bounds)
        {
            MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)row.bounds_min), bounds.Min);
            MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)row.bounds_max), bounds.Max);
        }
        return row;
    }

    static FoliagePatch Patch(in khaoz_producers_foliage_patch row, List<MeshHandle> handles) => new(
        handles[(int)row.mesh], (int)row.first_instance, (int)row.instance_count,
        new MeshBounds(new Vector3(row.bounds_min[0], row.bounds_min[1], row.bounds_min[2]),
            new Vector3(row.bounds_max[0], row.bounds_max[1], row.bounds_max[2])),
        new Vector2(row.root_min[0], row.root_min[1]), new Vector2(row.root_max[0], row.root_max[1]),
        row.max_height, (row.flags & (uint)KHAOZ_PRODUCERS_FOLIAGE_PATCH_CASTS_SHADOWS) != 0,
        row.lean_height, row.shiver_height, row.wind_scale_height,
        (row.flags & (uint)KHAOZ_PRODUCERS_FOLIAGE_PATCH_CUSTOM_MOTION) != 0);

    static unsafe Exception Refused(int status, in khaoz_producers_foliage_refusal refusal)
    {
        switch ((khaoz_producers_foliage_reason)refusal.reason)
        {
            case KHAOZ_PRODUCERS_FOLIAGE_REASON_RANK:
                return Argument("Foliage ranks must be finite, at least zero and less than one.", "instances");
            case KHAOZ_PRODUCERS_FOLIAGE_REASON_NOT_AFFINE:
                return Argument("Foliage transforms must be finite affine matrices.", "instances");
            case KHAOZ_PRODUCERS_FOLIAGE_REASON_SINGULAR:
                return Argument("Foliage transforms must not be singular.", "instances");
            case KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_UNUSABLE:
                return Argument("Foliage requires a model mesh, not a terrain material.", "handle");
            case KHAOZ_PRODUCERS_FOLIAGE_REASON_MESH_BOUNDS:
                return Argument("Foliage mesh bounds must be finite and ordered.", "boundsForMesh");
            case KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_BOUNDS:
                return Argument("Foliage transforms must produce finite world bounds.", "instances");
            case KHAOZ_PRODUCERS_FOLIAGE_REASON_WORLD_HEIGHT:
                return Argument("Foliage transforms must produce finite world bounds and height.", "instances");
        }
        sbyte* text = stackalloc sbyte[256];
        khaoz_last_error_message(text, 256);
        string message = $"The native foliage layout failed with status {status}: {new string(text)}";
        return status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY
            ? new OutOfMemoryException(message)
            : new InvalidOperationException(message);

        static ArgumentException Argument(string message, string parameter) => new(message, parameter);
    }
}
