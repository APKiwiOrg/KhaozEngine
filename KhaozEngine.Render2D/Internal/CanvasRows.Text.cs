using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Render2D.Internal;

/// <summary>A band of this width around each letter, under all letters of the text.</summary>
internal readonly record struct CanvasTextOutline(float Width, Vector4 Color);

/// <summary>The text again under itself, with its outline and blurred as in CSS.</summary>
internal readonly record struct CanvasTextShadow(Vector2 Offset, float Soft, Vector4 Color);

internal readonly record struct CanvasTextShadows(CanvasTextShadow First, CanvasTextShadow Second = default)
{
    public static implicit operator CanvasTextShadows(CanvasTextShadow shadow) => new(shadow);
}

internal sealed partial class CanvasRows
{
    /// <summary>The largest scale up to <paramref name="requested"/> at which every text since <paramref name="first"/>
    /// can be drawn. False without a text.</summary>
    internal bool TextRasterScale(int first, Vector2 requested, out Vector2 scale)
    {
        scale = requested;
        bool found = false;
        foreach (ref readonly var row in Written[first..])
        {
            if (row.kind != (uint)KHAOZ_CANVAS_TEXT) continue;
            found = true;
            float size = Tables.Texts[(int)(row.data - 1)].style.size;
            float edge = MathF.Max(row.parameters[0], row.parameters[1]);
            scale = new Vector2(LimitTextScale(scale.X, size, edge), LimitTextScale(scale.Y, size, edge));
        }
        return found;
    }

    private static float LimitTextScale(float scale, float size, float edge) =>
        LimitScale(LimitScale(scale, size, CanvasTextFormat.EmLimit), edge, CanvasTextFormat.EdgeLimit);

    private static float LimitScale(float scale, float value, float limit)
    {
        if (!(value * scale > limit)) return scale;
        float constrained = limit / value;
        return constrained * value <= limit ? constrained : FloatUlp.Down(constrained);
    }

    internal void Icon(NativeFont font, ReadOnlySpan<char> letter, Vector2 place, float size, Vector4 color) =>
        Text(font, letter, place, new khaoz_text_style { size = size, flags = (uint)khaoz_text_flags.KHAOZ_TEXT_NO_HEIGHT_FIT }, color);

    /// <summary>One line of text placed at its ascent or baseline, according to the flags.</summary>
    internal void Text(NativeFont font, ReadOnlySpan<char> text, Vector2 place, khaoz_text_style style, Vector4 color,
        uint flags = 0) => Text(font, text, place, style, color, default, default, flags);

    /// <summary>One line of text with an outline, a shadow or both. One that would not show costs nothing.</summary>
    internal void Text(NativeFont font, ReadOnlySpan<char> text, Vector2 place, khaoz_text_style style, Vector4 color,
        CanvasTextOutline outline, CanvasTextShadows shadow, uint flags = 0)
    {
        uint entry = Tables.Text(font, text, style);
        bool outlined = outline.Width != 0 && outline.Color.W != 0;
        Shadow(shadow.Second);
        Shadow(shadow.First);
        if (outlined)
            Letters(place, outline.Color, outline.Width, 0);
        Letters(place, color, 0, 0);

        void Shadow(CanvasTextShadow layer)
        {
            if (layer.Color.W != 0)
                Letters(place + layer.Offset, layer.Color, outlined ? outline.Width : 0, layer.Soft);
        }

        void Letters(Vector2 at, Vector4 ink, float width, float soft)
        {
            ref var row = ref Append(KHAOZ_CANVAS_TEXT);
            row.bounds[0] = at.X;
            row.bounds[1] = at.Y;
            Write(row.color, ink);
            row.parameters[0] = width;
            row.parameters[1] = soft;
            row.flags = flags;
            row.data = entry;
        }
    }
}
