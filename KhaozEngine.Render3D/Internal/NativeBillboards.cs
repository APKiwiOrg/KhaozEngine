using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal readonly ref struct NativeBillboards(ReadOnlySpan<Scene3D.BillboardItem> additive,
    ReadOnlySpan<Scene3D.BillboardItem> alpha, khaoz_render_effect_settings settings)
{
    readonly ReadOnlySpan<Scene3D.BillboardItem> _additive = additive;
    readonly ReadOnlySpan<Scene3D.BillboardItem> _alpha = alpha;

    internal int Count => _additive.Length + _alpha.Length;
    internal khaoz_render_effect_settings Settings => settings;

    internal void WriteRows(Span<byte> bytes)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_display_billboard>(bytes);
        Write(rows[.._additive.Length], _additive, 1);
        Write(rows[_additive.Length..], _alpha, 0);
    }

    static void Write(Span<khaoz_render_display_billboard> rows, ReadOnlySpan<Scene3D.BillboardItem> items, uint additive)
    {
        for (int i = 0; i < items.Length; i++)
        {
            ref readonly var item = ref items[i];
            var row = new khaoz_render_display_billboard { size = item.Size, additive = additive };
            WriteLanes(row.center, in item.Center);
            WriteLanes(row.color, in item.Color);
            rows[i] = row;
        }
    }

    internal static void WriteLanes<T>(Span<float> lanes, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(lanes), in value);
}
