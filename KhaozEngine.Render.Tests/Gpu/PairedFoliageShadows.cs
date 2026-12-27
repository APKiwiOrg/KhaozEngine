using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds what native foliage casts to managed: the slots and draws of each cascade, the resting plants of each point row, and both maps.</summary>
internal static class PairedFoliageShadows
{
    const int SlotBytes = 256, ReadBytes = 144, Faces = 6;

    /// <summary>What native cast in one frame.</summary>
    internal readonly record struct Cast(khaoz_render_foliage_shadow_stats Stats, khaoz_render_foliage_call[] Calls,
        khaoz_render_foliage_point_run[] Runs);

    internal static Cast Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList trace, ITestOutputHelper output)
    {
        var stats = Rows<khaoz_render_foliage_shadow_stats>(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SHADOW).SingleOrDefault();
        var calls = CompareCascades(managed, native, trace, stats);
        var runs = ComparePointRows(managed, native, trace, stats);
        int texels = PairedSkinShadows.CompareAtlas(managed, native);
        bool points = native.ResolvedPointShadows.MaxShadowedLights != 0 && native.PointShadowedLights != 0;
        PairedPointShadowUploads.Compare(managed, native, trace, compareAtlas: points);
        output.WriteLine($"{stats.caster_count} casting patches, {calls.Length} cascade draws of {stats.cascade_instance_count} plants, "
            + $"{runs.Length} point runs of {runs.Sum(run => run.instance_count)} plants, {stats.point_upload_bytes} proxy bytes, "
            + $"{texels} cascade texels and the point rows are equal.");
        return new(stats, calls, runs);
    }

    /// <summary>The managed draws of a frame that read the instances of a batch, in their order.</summary>
    internal static IEnumerable<(RecordingGpuCommandList.DrawBindings Draw, (ulong Batch, uint Patch, bool Solid) Patch)> Plants(
        Scene3D managed, RecordingGpuCommandList trace) =>
        from draw in trace.Bindings
        where draw.VertexBuffers.ContainsKey(0) && draw.VertexBuffers.ContainsKey(1)
        let patch = managed.FoliagePatchForTests(draw.VertexBuffers[0], draw.VertexBuffers[1], Second(draw), draw.InstanceStart)
        where patch is not null
        select (draw, patch.Value);

    static khaoz_render_foliage_call[] CompareCascades(Scene3D managed, Scene3D native, RecordingGpuCommandList trace,
        in khaoz_render_foliage_shadow_stats stats)
    {
        var calls = Rows<khaoz_render_foliage_call>(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_CALLS);
        var counts = ((ReadOnlySpan<uint>)stats.cascade_draw_counts).ToArray();
        var cascades = counts.SelectMany((count, cascade) => Enumerable.Repeat((uint)cascade, (int)count));
        Assert.Equal(calls.Length, counts.Sum(count => count));
        Assert.Equal(Plants(managed, trace).Take(managed.FoliageShadowDrawCalls).Select(plants => (plants.Draw.Sets[0].DynamicOffset / SlotBytes,
                plants.Patch.Batch, plants.Patch.Patch, plants.Draw.InstanceStart, plants.Draw.InstanceCount, plants.Draw.ElementCount,
                plants.Draw.Sets[1].DynamicOffset, plants.Patch.Solid)),
            cascades.Zip(calls, (cascade, call) => (cascade, call.batch_key, call.patch, call.first_instance, call.instance_count,
                call.index_count, call.slot_offset, call.opaque != 0)));

        var slots = PairedFoliage.Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_CASCADE_SLOTS);
        int used = stats.caster_count == 0 || !native.LastShadowPassDiagnostics.Active ? 0 : native.LastShadowPassDiagnostics.CascadeCount;
        Assert.Equal(used == 0, slots.Length == 0);
        if (used != 0) Assert.Contains(trace.Uploads, upload => upload.Data is { } data && HoldsSlots(data));
        return calls;

        // The rest of a slot is not read, and a slot past the cascades keeps old bytes.
        bool HoldsSlots(byte[] uploaded) => uploaded.Length == slots.Length && Enumerable.Range(0, used).All(slot =>
            uploaded.AsSpan(slot * SlotBytes, ReadBytes).SequenceEqual(slots.AsSpan(slot * SlotBytes, ReadBytes)));
    }

    static khaoz_render_foliage_point_run[] ComparePointRows(Scene3D managed, Scene3D native, RecordingGpuCommandList trace,
        in khaoz_render_foliage_shadow_stats stats)
    {
        var proxies = trace.Uploads.Where(upload => managed.HoldsFoliageProxiesForTests(upload.Buffer)).SelectMany(upload => upload.Data!).ToArray();
        Assert.Equal(proxies.Length, (long)stats.point_upload_bytes);
        Assert.Equal(proxies, PairedFoliage.Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_INSTANCES));

        var runs = Rows<khaoz_render_foliage_point_run>(native, KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_POINT_RUNS);
        var drawn = new List<(ulong, ulong, uint, uint)>();
        for (int start = 0, end; start < runs.Length; start = end)
        {
            end = start + runs.Skip(start).TakeWhile(run => run.light == runs[start].light).Count();
            var row = runs[start..end].Select(run => (run.batch_key, run.mesh_key, run.first_instance, run.instance_count)).ToArray();
            for (int face = 0; face < Faces; face++) drawn.AddRange(row);
        }
        Assert.Equal(from draw in trace.Bindings
                     where draw.VertexBuffers.ContainsKey(0) && draw.VertexBuffers.ContainsKey(1)
                     let plant = managed.FoliageProxyForTests(draw.VertexBuffers[0], draw.VertexBuffers[1], Second(draw), draw.InstanceStart)
                     where plant is not null
                     select (plant.Value.Batch, plant.Value.Mesh, draw.InstanceStart, draw.InstanceCount), drawn);
        Assert.Equal(drawn.Count, (int)stats.point_draw_count);
        return runs;
    }

    static IGpuResourceSet? Second(RecordingGpuCommandList.DrawBindings draw) => draw.Sets.TryGetValue(1, out var bound) ? bound.Set : null;

    static T[] Rows<T>(Scene3D native, khaoz_render_diagnostic_kind kind) where T : unmanaged =>
        MemoryMarshal.Cast<byte, T>(PairedFoliage.Recorded(native, kind)).ToArray();
}
