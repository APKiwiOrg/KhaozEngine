using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_canvas_sampler;

namespace KhaozEngine.Render2D.Internal;

internal readonly record struct CanvasGradientStop(float Offset, Vector4 Color);
internal readonly record struct CanvasVertex(Vector2 Position, Vector2 Uv, Vector4 Color);

/// <summary>The list of one group in C++. C# writes entries and counts straight into it, without a call for each.</summary>
internal sealed unsafe class CanvasTables : IDisposable
{
    internal CanvasTables()
    {
        khaoz_canvas_list* list;
        ulong token;
        khaoz_canvas_refusal refusal;
        NativeCanvas.Check(khaoz_canvas_list_create(&token, &list, &refusal), refusal);
        Token = token;
        List = list;
    }

    internal ulong Token { get; private set; }
    internal khaoz_canvas_list* List { get; private set; }

    internal ReadOnlySpan<khaoz_canvas_picture> Pictures => new(List->pictures, (int)List->picture_count);
    internal ReadOnlySpan<khaoz_canvas_fill> Fills => new(List->fills, (int)List->fill_count);
    internal ReadOnlySpan<khaoz_canvas_text> Texts => new(List->texts, (int)List->text_count);
    internal ReadOnlySpan<char> Units => new(List->units, (int)List->unit_count);

    /// <summary>Makes room for so many more entries. The arrays may move.</summary>
    internal void Reserve(int rows = 0, int fills = 0, int texts = 0, int units = 0)
    {
        var room = new khaoz_canvas_list_room
        {
            size = (uint)sizeof(khaoz_canvas_list_room),
            version = KHAOZ_CANVAS_LIST_VERSION,
            rows = checked(List->row_count + (uint)rows),
            fills = checked(List->fill_count + (uint)fills),
            texts = checked(List->text_count + (uint)texts),
            units = checked(List->unit_count + (uint)units),
        };
        khaoz_canvas_refusal refusal;
        NativeCanvas.Check(khaoz_canvas_list_reserve(Token, &room, &refusal), refusal);
    }

    internal void Clear()
    {
        khaoz_canvas_refusal refusal;
        NativeCanvas.Check(khaoz_canvas_list_clear(Token, &refusal), refusal);
    }

    public void Dispose()
    {
        if (Token == 0) return;
        khaoz_canvas_refusal refusal;
        NativeCanvas.Check(khaoz_canvas_list_destroy(Token, &refusal), refusal);
        Token = 0;
        List = null;
    }

    /// <summary>Copies the text, so the caller may reuse its memory.</summary>
    internal uint Text(NativeFont font, ReadOnlySpan<char> text, khaoz_text_style style)
    {
        khaoz_canvas_list* list = List;
        uint start = list->unit_count, length = (uint)text.Length;
        if (list->text_count == list->text_room || length > list->unit_room - start)
            Reserve(texts: 1, units: text.Length);
        text.CopyTo(new Span<char>(list->units + start, text.Length));
        list->texts[list->text_count++] = new() { font = font.Token, style = style, start = start, unit_count = length };
        list->unit_count += length;
        return list->text_count;
    }

    internal uint Picture(IGpuTexture texture, bool linear)
    {
        var picture = new khaoz_canvas_picture
        {
            texture = NativeCanvas.Token(texture),
            sampler = (uint)(linear ? KHAOZ_CANVAS_LINEAR : KHAOZ_CANVAS_POINT),
        };
        uint number;
        khaoz_canvas_refusal refusal;
        NativeCanvas.Check(khaoz_canvas_list_picture(Token, &picture, &number, &refusal), refusal);
        GC.KeepAlive(texture);
        return number;
    }

    internal uint Fill(khaoz_canvas_fill_kind kind, Vector4 geometry, ReadOnlySpan<CanvasGradientStop> stops,
        uint picture = 0, Vector4 tile = default)
    {
        if (stops.Length > 8)
            throw new ArgumentOutOfRangeException(nameof(stops));
        if (List->fill_count == List->fill_room)
            Reserve(fills: 1);
        ref var fill = ref List->fills[List->fill_count++];
        fill = default;
        fill.kind = (uint)kind;
        fill.stop_count = (uint)stops.Length;
        fill.picture = picture;
        CanvasRows.Write(fill.geometry, geometry);
        CanvasRows.Write(fill.tile, tile);
        Span<float> colors = fill.colors;
        for (int index = 0; index < stops.Length; index++)
        {
            fill.offsets[index] = stops[index].Offset;
            CanvasRows.Write(colors.Slice(index * 4, 4), stops[index].Color);
        }
        return List->fill_count;
    }

    internal uint PictureMix(Vector4 secondUv, float share) =>
        Fill(khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_PICTURE_MIX, secondUv, [], tile: new(share, 0, 0, 0));

    internal uint Gradient(Vector4 geometry, ReadOnlySpan<CanvasGradientStop> stops, bool radial) =>
        Fill(radial ? khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_RADIAL : khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_LINEAR, geometry, stops);
}
