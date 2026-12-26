using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal static class NativeBeamRows
{
    internal static void Write(Span<byte> bytes, ReadOnlySpan<Scene3D.BeamItem> items)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_beam>(bytes);
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref items[i];
            var row = new khaoz_render_beam { width = item.Width };
            NativeBillboards.WriteLanes(row.a, in item.A);
            NativeBillboards.WriteLanes(row.b, in item.B);
            NativeBillboards.WriteLanes(row.core, in item.CoreColor);
            NativeBillboards.WriteLanes(row.glow, in item.GlowColor);
            NativeBillboards.WriteLanes(row.shape, in item.Shape);
            NativeBillboards.WriteLanes(row.animation, in item.Anim);
            rows[i] = row;
        }
    }
}
