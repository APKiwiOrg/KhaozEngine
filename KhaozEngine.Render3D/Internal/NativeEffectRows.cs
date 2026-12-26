using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal static class NativeEffectRows
{
    internal static void WriteBeams(Span<byte> bytes, ReadOnlySpan<Scene3D.BeamItem> items)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_beam>(bytes);
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref items[i];
            var row = new khaoz_render_beam { width = item.Width };
            WriteLanes(row.a, in item.A);
            WriteLanes(row.b, in item.B);
            WriteLanes(row.core, in item.CoreColor);
            WriteLanes(row.glow, in item.GlowColor);
            WriteLanes(row.shape, in item.Shape);
            WriteLanes(row.animation, in item.Anim);
            rows[i] = row;
        }
    }

    internal static void WriteTrails(Span<byte> bytes, ReadOnlySpan<Scene3D.TrailItem> items)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_trail_style>(bytes);
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref items[i];
            var row = new khaoz_render_trail_style
            {
                first_sample = (uint)item.Start, sample_count = (uint)item.Count,
                additive = item.Style.Blend == TrailBlend.Alpha ? 0u : 1u,
                soft_edge = item.Style.SoftEdge,
            };
            WriteLanes(row.color, item.Style.Color.ToVector4());
            rows[i] = row;
        }
    }

    internal static void WriteSamples(Span<byte> bytes, ReadOnlySpan<TrailSample> samples)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_trail_sample>(bytes);
        for (int i = 0; i < samples.Length; i++)
        {
            ref readonly var item = ref samples[i];
            var row = new khaoz_render_trail_sample { half_width = item.HalfWidth, alpha = item.Alpha };
            WriteLanes(row.position, item.Position);
            WriteLanes(row.facing, item.Facing);
            rows[i] = row;
        }
    }

    internal static void WriteTexturedBillboards(Span<byte> bytes, ReadOnlySpan<Scene3D.TexturedBillboardItem> items)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_textured_billboard>(bytes);
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref items[i];
            var row = new khaoz_render_textured_billboard
            {
                texture_key = NativeSceneAssets.TextureKey(item.TexIndex),
                additive = (uint)item.Blend,
                size = item.Size,
            };
            WriteLanes(row.center, in item.Center);
            WriteLanes(row.source_uv, in item.SourceUv);
            WriteLanes(row.color, in item.Color);
            rows[i] = row;
        }
    }

    internal static void WriteOverlays(Span<byte> bytes, ReadOnlySpan<(MeshHandle Mesh, Matrix4x4 World)> items)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_overlay_mesh>(bytes);
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref items[i];
            var row = new khaoz_render_overlay_mesh { mesh_key = NativeSceneAssets.MeshKey(item.Mesh) };
            WriteLanes(row.world, in item.World);
            rows[i] = row;
        }
    }

    internal static void WriteLanes<T>(Span<float> lanes, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(lanes), in value);
}
