using System;
using System.Collections.Generic;
using System.Diagnostics;
using KhaozEngine.Render2D;

namespace KhaozEngine.Gui
{
    /// <summary>One visual line of wrapped text as a UTF-16 range. <see cref="Length"/> excludes the line's
    /// ending <c>'\n'</c>.</summary>
    internal readonly record struct TextAreaLine(int Start, int Length);

    /// <summary>
    /// Greedy word wrap and caret geometry for multi-line text. A <c>'\n'</c> ends a line. Words wrap after the
    /// last space that fits, trailing spaces stay on their line, and a word wider than the line hard breaks
    /// between scalars. Every line holds at least one scalar and a surrogate pair is never split. A width that is
    /// not positive puts every scalar on its own line. Each word and space run is measured once and the widths are
    /// summed, so a long text lays out in linear time. Caret X positions use the same summation as the wrap.
    /// </summary>
    internal static class TextAreaLayout
    {
        internal static IReadOnlyList<TextAreaLine> Wrap(ITextMeasurer font, string text, float width, float scale = 1f)
        {
            var lines = new List<TextAreaLine>();
            int start = 0;
            while (true)
            {
                int newline = text.IndexOf('\n', start);
                int stop = newline < 0 ? text.Length : newline;
                if (width > 0f) WrapParagraph(font, text, start, stop, width, scale, lines);
                else SplitScalars(text, start, stop, lines);
                if (newline < 0) return lines;
                start = newline + 1;
            }
        }

        /// <summary>The visual line and X offset of <paramref name="caret"/>. A caret at a soft wrap sits at the
        /// start of the following line.</summary>
        internal static (int Line, float X) CaretPosition(ITextMeasurer font, string text, IReadOnlyList<TextAreaLine> lines,
            int caret, float scale = 1f)
        {
            if (lines.Count == 0) return (0, 0f);
            caret = Math.Clamp(caret, 0, text.Length);
            Debug.Assert(caret == 0 || caret == text.Length
                || !(char.IsHighSurrogate(text[caret - 1]) && char.IsLowSurrogate(text[caret])),
                "The caret must sit on a scalar boundary, never inside a surrogate pair.");
            int line = LineOf(lines, caret);
            TextAreaLine l = lines[line];
            int end = Math.Min(caret, l.Start + l.Length);
            if (font is SpriteFont { CanvasSource: not null } themed)
                return (line, ThemeCaret(themed, text, l.Start, end, l.Start + l.Length) * scale);
            float x = 0f;
            for (int i = l.Start; i < end;)
            {
                int runEnd = RunEnd(text, i, end);
                x += font.Measure(text.AsSpan(i, runEnd - i)).X * scale;
                i = runEnd;
            }
            return (line, x);
        }

        /// <summary>The scalar boundary on <paramref name="line"/> nearest to <paramref name="x"/>. The end of a
        /// soft wrapped line renders on the next line, so it is never returned for this one.</summary>
        internal static int IndexAt(ITextMeasurer font, string text, IReadOnlyList<TextAreaLine> lines, int line, float x,
            float scale = 1f)
        {
            if (lines.Count == 0) return 0;
            line = Math.Clamp(line, 0, lines.Count - 1);
            TextAreaLine l = lines[line];
            int end = Math.Min(l.Start + l.Length, text.Length);
            if (l.Length > 0 && line + 1 < lines.Count && lines[line + 1].Start == end)
                end = PreviousBoundary(text, l.Start, end);
            if (font is SpriteFont { CanvasSource: not null } themed)
            {
                int lineEnd = l.Start + l.Length;
                float previous = 0;
                for (int i = l.Start; i < end;)
                {
                    int next = i + ScalarLength(text, i, end);
                    float right = ThemeCaret(themed, text, l.Start, next, lineEnd) * scale;
                    if (x < (previous + right) / 2) return i;
                    previous = right;
                    i = next;
                }
                return end;
            }

            float left = 0f;
            for (int i = l.Start; i < end;)
            {
                int n = ScalarLength(text, i, end);
                float w = font.Measure(text.AsSpan(i, n)).X * scale;
                if (x < left + w / 2f) return i;
                left += w;
                i += n;
            }
            return end;
        }

        static void WrapParagraph(ITextMeasurer font, string text, int start, int stop, float width, float scale,
            List<TextAreaLine> lines)
        {
            int lineStart = start;
            float lineWidth = 0f;
            for (int i = start; i < stop;)
            {
                int runEnd = RunEnd(text, i, stop);
                float w = font.Measure(text.AsSpan(i, runEnd - i)).X * scale;
                float joined = WithPredecessor(font, text, lineStart, i, runEnd, scale, w);
                if (text[i] == ' ' || lineWidth + joined <= width)
                {
                    lineWidth += joined;
                }
                else
                {
                    if (i > lineStart)
                    {
                        lines.Add(new TextAreaLine(lineStart, i - lineStart));
                        lineStart = i;
                    }
                    lineWidth = w <= width ? w : HardBreak(font, text, i, runEnd, width, scale, lines, ref lineStart);
                }
                i = runEnd;
            }
            lines.Add(new TextAreaLine(lineStart, stop - lineStart));
        }

        /// <summary>Breaks a word wider than the line between scalars, measuring each scalar once. Starts on an
        /// empty line and returns the width of the last, still open line.</summary>
        static float HardBreak(ITextMeasurer font, string text, int start, int end, float width, float scale,
            List<TextAreaLine> lines, ref int lineStart)
        {
            float lineWidth = 0f;
            for (int i = start; i < end;)
            {
                int n = ScalarLength(text, i, end);
                float w = font.Measure(text.AsSpan(i, n)).X * scale;
                float joined = WithPredecessor(font, text, lineStart, i, i + n, scale, w);
                if (i > lineStart && lineWidth + joined > width)
                {
                    lines.Add(new TextAreaLine(lineStart, i - lineStart));
                    lineStart = i;
                    lineWidth = 0f;
                    joined = w;
                }
                lineWidth += joined;
                i += n;
            }
            return lineWidth;
        }

        private static float ThemeCaret(SpriteFont font, string text, int start, int boundary, int end)
        {
            if (boundary <= start) return 0;
            if (boundary >= end) return font.Measure(text.AsSpan(start, end - start)).X;
            int units = ScalarLength(text, boundary, end);
            return font.Measure(text.AsSpan(start, boundary + units - start)).X -
                font.Measure(text.AsSpan(boundary, units)).X;
        }

        private static float WithPredecessor(ITextMeasurer font, string text, int start, int at, int end,
            float scale, float standalone)
        {
            if (at <= start || font is not SpriteFont { CanvasSource: not null }) return standalone;
            int previous = PreviousBoundary(text, start, at);
            return (font.Measure(text.AsSpan(previous, end - previous)).X -
                font.Measure(text.AsSpan(previous, at - previous)).X) * scale;
        }

        static void SplitScalars(string text, int start, int stop, List<TextAreaLine> lines)
        {
            if (start == stop) lines.Add(new TextAreaLine(start, 0));
            for (int i = start; i < stop;)
            {
                int n = ScalarLength(text, i, stop);
                lines.Add(new TextAreaLine(i, n));
                i += n;
            }
        }

        /// <summary>The last line starting at or before <paramref name="index"/>.</summary>
        static int LineOf(IReadOnlyList<TextAreaLine> lines, int index)
        {
            int lo = 0, hi = lines.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (lines[mid].Start <= index) lo = mid;
                else hi = mid - 1;
            }
            return lo;
        }

        /// <summary>The end of the space run or word run starting at <paramref name="i"/>.</summary>
        static int RunEnd(string text, int i, int stop)
        {
            bool space = text[i] == ' ';
            int j = i + 1;
            while (j < stop && (text[j] == ' ') == space) j++;
            return j;
        }

        static int ScalarLength(string text, int i, int stop) =>
            char.IsHighSurrogate(text[i]) && i + 1 < stop && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;

        static int PreviousBoundary(string text, int start, int end) =>
            end - 2 >= start && char.IsLowSurrogate(text[end - 1]) && char.IsHighSurrogate(text[end - 2]) ? end - 2 : end - 1;
    }
}
