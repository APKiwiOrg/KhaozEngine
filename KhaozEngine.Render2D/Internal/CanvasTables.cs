using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_sampler;

namespace KhaozEngine.Render2D.Internal;

internal readonly record struct CanvasGradientStop(float Offset, Vector4 Color);
internal readonly record struct CanvasVertex(Vector2 Position, Vector2 Uv, Vector4 Color);

internal sealed class CanvasTables
{
    readonly Dictionary<(ulong, uint), uint> _imageIndices = new();
    khaoz_canvas_picture[] _pictures = [];
    khaoz_canvas_fill[] _fills = [];
    khaoz_canvas_text[] _texts = [];
    char[] _units = [];
    int _pictureCount;
    int _fillCount;
    int _textCount;
    int _unitCount;

    internal ReadOnlySpan<khaoz_canvas_picture> Pictures => _pictures.AsSpan(0, _pictureCount);
    internal ReadOnlySpan<khaoz_canvas_fill> Fills => _fills.AsSpan(0, _fillCount);
    internal ReadOnlySpan<khaoz_canvas_text> Texts => _texts.AsSpan(0, _textCount);
    internal ReadOnlySpan<char> Units => _units.AsSpan(0, _unitCount);

    internal void Clear()
    {
        _imageIndices.Clear();
        _pictureCount = 0;
        _fillCount = 0;
        _textCount = 0;
        _unitCount = 0;
    }

    /// <summary>Copies the text, so the caller may reuse its memory.</summary>
    internal uint Text(NativeFont font, ReadOnlySpan<char> text, khaoz_text_style style)
    {
        if (_unitCount + text.Length > _units.Length)
            Array.Resize(ref _units, Math.Max(checked(_unitCount + text.Length), Math.Max(256, _units.Length * 2)));
        if (_textCount == _texts.Length)
            Array.Resize(ref _texts, Math.Max(16, checked(_texts.Length * 2)));
        text.CopyTo(_units.AsSpan(_unitCount));
        _texts[_textCount++] = new()
        {
            font = font.Token,
            style = style,
            start = (uint)_unitCount,
            unit_count = (uint)text.Length,
        };
        _unitCount += text.Length;
        return (uint)_textCount;
    }

    internal uint Picture(IGpuTexture texture, bool linear)
    {
        var key = (NativeCanvas.Token(texture), (uint)(linear ? KHAOZ_CANVAS_LINEAR : KHAOZ_CANVAS_POINT));
        if (_imageIndices.TryGetValue(key, out uint number))
            return number;

        if (_pictureCount == _pictures.Length)
            Array.Resize(ref _pictures, Math.Max(16, checked(_pictures.Length * 2)));
        _pictures[_pictureCount++] = new() { texture = key.Item1, sampler = key.Item2 };
        number = (uint)_pictureCount;
        _imageIndices.Add(key, number);
        return number;
    }

    internal uint Fill(khaoz_canvas_fill_kind kind, Vector4 geometry, ReadOnlySpan<CanvasGradientStop> stops,
        uint picture = 0, Vector4 tile = default)
    {
        if (stops.Length > 8)
            throw new ArgumentOutOfRangeException(nameof(stops));
        if (_fillCount == _fills.Length)
            Array.Resize(ref _fills, Math.Max(16, checked(_fills.Length * 2)));
        ref var fill = ref _fills[_fillCount++];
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
        return (uint)_fillCount;
    }

    internal uint PictureMix(Vector4 secondUv, float share) =>
        Fill(khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_PICTURE_MIX, secondUv, [], tile: new(share, 0, 0, 0));

    internal uint Gradient(Vector4 geometry, ReadOnlySpan<CanvasGradientStop> stops, bool radial) =>
        Fill(radial ? khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_RADIAL : khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_LINEAR, geometry, stops);
}
