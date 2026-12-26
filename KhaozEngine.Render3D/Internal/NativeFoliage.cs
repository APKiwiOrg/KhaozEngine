using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_render_foliage_flags;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The pixel scale a frame gives its foliage, and the one of the frame before.</summary>
internal readonly record struct FoliagePixelScale(float Current, float Previous, bool HasPrevious);

/// <summary>The camera volume that a recorded view drew its foliage in.</summary>
internal readonly record struct FoliageCull(Matrix4x4 ViewProjection, int Draws);

/// <summary>The foliage of one packet, reused from frame to frame.</summary>
internal sealed class NativeFoliage
{
    readonly List<ModelRenderer.FoliageUniforms> _slots = new();
    readonly List<khaoz_render_foliage_draw> _draws = new(), _casters = new();
    readonly List<FoliageBatch> _unloaded = new();

    internal ReadOnlySpan<ModelRenderer.FoliageUniforms> Slots => CollectionsMarshal.AsSpan(_slots);
    internal ReadOnlySpan<khaoz_render_foliage_draw> Draws => CollectionsMarshal.AsSpan(_draws);
    internal ReadOnlySpan<khaoz_render_foliage_draw> Casters => CollectionsMarshal.AsSpan(_casters);

    /// <summary>The batches of the packet that still hold their packed instances.</summary>
    internal List<FoliageBatch> Unloaded => _unloaded;

    /// <summary>What the scene takes over once the packet is recorded. A view without motion rolls no scale.</summary>
    internal FoliagePixelScale? Scale { get; private set; }
    internal FoliageCull? Cull { get; private set; }

    /// <summary>Starts a packet with the slots of every submission, which the caller finishes in place.</summary>
    internal Span<ModelRenderer.FoliageUniforms> Begin(List<ModelRenderer.FoliageUniforms> slots,
        FoliagePixelScale? scale, FoliageCull? cull)
    {
        _draws.Clear();
        _casters.Clear();
        _unloaded.Clear();
        (Scale, Cull) = (scale, cull);
        _slots.Clear();
        _slots.AddRange(slots);
        return CollectionsMarshal.AsSpan(_slots);
    }

    internal void AddDraw(FoliageBatch batch, int patch, int count, int slot, in MeshBounds bounds, float cullRadius) =>
        Add(_draws, batch, patch, count, slot, in bounds, cullRadius);

    internal void AddCaster(FoliageBatch batch, int patch, int count, int slot, in MeshBounds bounds, float cullRadius) =>
        Add(_casters, batch, patch, count, slot, in bounds, cullRadius);

    void Add(List<khaoz_render_foliage_draw> rows, FoliageBatch batch, int patch, int count, int slot,
        in MeshBounds bounds, float cullRadius)
    {
        var row = new khaoz_render_foliage_draw
        {
            batch_key = batch.PacketKey,
            patch = (uint)patch,
            instance_count = (uint)count,
            uniform_slot = (uint)slot,
            flags = (batch.PreparedAnchor is null ? 0u : (uint)KHAOZ_RENDER_FOLIAGE_ANCHORED)
                | (Cull is null ? (uint)KHAOZ_RENDER_FOLIAGE_UNCULLED : 0u),
            cull_radius = cullRadius,
        };
        MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)row.bounds_min), bounds.Min);
        MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)row.bounds_max), bounds.Max);
        rows.Add(row);
        if (batch.Pending is null || _unloaded.Count > 0 && _unloaded[^1] == batch) return;
        if (!_unloaded.Contains(batch)) _unloaded.Add(batch);
    }
}
