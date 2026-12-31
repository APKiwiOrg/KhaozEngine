using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Render2D.Internal;

internal sealed class NativeFontException(int status, khaoz_text_refusal refusal)
    : InvalidOperationException(NativeGpuApi.Message("Use native font"))
{
    internal int Status { get; } = status;
    internal khaoz_text_reason Reason { get; } = (khaoz_text_reason)refusal.reason;
    internal uint Table { get; } = refusal.table;
    internal uint Piece { get; } = refusal.piece;
}

/// <summary>Owns one native font. Any thread may measure with it until it is disposed.</summary>
internal sealed unsafe class NativeFont : IDisposable
{
    ulong _token;

    internal NativeFont(ReadOnlySpan<byte> file)
    {
        fixed (byte* bytes = file)
        {
            var desc = new khaoz_text_font_desc
            {
                size = (uint)sizeof(khaoz_text_font_desc),
                version = KHAOZ_TEXT_DESCRIPTOR_VERSION,
                bytes = bytes,
                byte_count = (ulong)file.Length,
            };
            ulong token;
            khaoz_text_refusal refusal;
            Check(khaoz_text_font_create(&desc, &token, &refusal), refusal);
            _token = token;
        }
    }

    /// <summary>The em size at which this font is as high from ascent to descent as a <c>SpriteFont</c> of the given size.</summary>
    internal float EmSize(float spriteFontSize)
    {
        khaoz_text_metrics em = Metrics(1);
        return spriteFontSize / (em.ascent + em.descent);
    }

    internal khaoz_text_metrics Metrics(float size)
    {
        khaoz_text_metrics metrics;
        khaoz_text_refusal refusal;
        Check(khaoz_text_font_metrics(Token, size, &metrics, &refusal), refusal);
        return metrics;
    }

    internal Vector2 VerticalMetrics(float size)
    {
        khaoz_text_metrics metrics = Metrics(size);
        return new(metrics.ascent, metrics.descent);
    }

    internal Vector4 GlyphBounds(int scalar)
    {
        khaoz_text_glyph_bounds bounds;
        khaoz_text_refusal refusal;
        Check(khaoz_text_font_glyph_bounds(Token, (uint)scalar, &bounds, &refusal), refusal);
        return new(bounds.left, bounds.top, bounds.right, bounds.bottom);
    }

    internal float Measure(ReadOnlySpan<char> text, khaoz_text_style style)
    {
        fixed (char* units = text)
        {
            float width;
            khaoz_text_refusal refusal;
            Check(khaoz_text_measure(Token, &style, (ushort*)units, (uint)text.Length, &width, &refusal), refusal);
            return width;
        }
    }

    /// <summary>Fills <paramref name="lines"/> from the unit <paramref name="start"/> on.</summary>
    internal khaoz_text_break_result Break(ReadOnlySpan<char> text, khaoz_text_style style, float maxWidth,
        khaoz_text_break_options options, khaoz_text_align align, Span<khaoz_text_line> lines, uint start = 0)
    {
        fixed (char* units = text)
        fixed (khaoz_text_line* output = lines)
        {
            var desc = new khaoz_text_break_desc
            {
                size = (uint)sizeof(khaoz_text_break_desc),
                version = KHAOZ_TEXT_DESCRIPTOR_VERSION,
                style = style,
                max_width = maxWidth,
                align = (uint)align,
                options = (uint)options,
                start = start,
                unit_count = (uint)text.Length,
                text = (ushort*)units,
            };
            khaoz_text_break_result result;
            khaoz_text_refusal refusal;
            Check(khaoz_text_break(Token, &desc, output, (uint)lines.Length, &result, &refusal), refusal);
            return result;
        }
    }

    public void Dispose()
    {
        if (_token == 0) return;
        khaoz_text_refusal refusal;
        Check(khaoz_text_font_destroy(_token, &refusal), refusal);
        _token = 0;
    }

    internal ulong Token => _token != 0 ? _token : throw new ObjectDisposedException(nameof(NativeFont));

    internal static void Check(int status, khaoz_text_refusal refusal)
    {
        if (status != 0) throw new NativeFontException(status, refusal);
    }
}
