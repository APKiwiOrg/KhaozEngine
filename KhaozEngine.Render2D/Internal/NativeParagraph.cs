using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Render2D.Internal;

/// <summary>Breaks a text of several styles, and of gaps for pictures, into lines as one text.</summary>
internal static unsafe class NativeParagraph
{
    /// <summary>The character that a gap stands for in the text.</summary>
    internal const char GapCharacter = (char)KHAOZ_TEXT_GAP;

    /// <summary>The next <paramref name="length"/> characters of the text in one style.</summary>
    internal static khaoz_text_piece Text(NativeFont font, khaoz_text_style style, float lineHeight, int length) =>
        new() { font = font.Token, style = style, height = lineHeight, unit_count = (uint)length };

    /// <summary>Room for a picture in the place of one <see cref="GapCharacter"/>. A shift moves it down.</summary>
    internal static khaoz_text_piece Gap(float width, float height, float shift = 0) =>
        new() { gap_width = width, height = height, gap_shift = shift, unit_count = 1 };

    /// <summary>Fills <paramref name="lines"/> and <paramref name="runs"/> from the unit <paramref name="start"/> on.
    /// One run for each piece and two for each line are always enough.</summary>
    internal static khaoz_text_paragraph_result Break(ReadOnlySpan<char> text, ReadOnlySpan<khaoz_text_piece> pieces,
        float maxWidth, khaoz_text_break_options options, khaoz_text_align align, Span<khaoz_text_paragraph_line> lines,
        Span<khaoz_text_run> runs, uint start = 0)
    {
        fixed (char* units = text)
        fixed (khaoz_text_piece* first = pieces)
        fixed (khaoz_text_paragraph_line* line = lines)
        fixed (khaoz_text_run* run = runs)
        {
            var desc = new khaoz_text_paragraph_desc
            {
                size = (uint)sizeof(khaoz_text_paragraph_desc),
                version = KHAOZ_TEXT_DESCRIPTOR_VERSION,
                pieces = first,
                text = (ushort*)units,
                piece_count = (uint)pieces.Length,
                unit_count = (uint)text.Length,
                start = start,
                max_width = maxWidth,
                align = (uint)align,
                options = (uint)options,
            };
            khaoz_text_paragraph_result result;
            khaoz_text_refusal refusal;
            NativeFont.Check(khaoz_text_break_pieces(&desc, line, (uint)lines.Length, run, (uint)runs.Length, &result, &refusal), refusal);
            return result;
        }
    }
}
