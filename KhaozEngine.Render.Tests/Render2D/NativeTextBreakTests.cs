using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Native;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_text_break_options;
using static KhaozEngine.Native.Interop.khaoz_text_flags;

namespace KhaozEngine.Tests.Render2D
{
    public sealed class NativeTextBreakTests
    {
        sealed class ManagedFont(BakedFont baked) : ITextMeasurer
        {
            public float LineHeight => baked.LineHeight;
            public Vector2 Measure(string text) => Measure(text.AsSpan());
            public Vector2 Measure(ReadOnlySpan<char> text) =>
                new(SpriteFont.MeasureWidth(baked.Glyphs, text), baked.LineHeight);
        }

        // Letters, a missing one, a pair, control characters and a carriage return without a line break.
        static readonly string[] Words =
        [
            "a", "I", "the", "AVATAR", "To", "Wort", "Töne", "größer", "Ärger", "Übermaß", "1.234,50", "11:47", "x-y",
            "Donaudampfschifffahrtsgesellschaft", "incomprehensibilities", "漢字", "\U0001F600", "tab\tbed", "cr\rcr", "\t",
        ];

        static readonly string[] Gaps = [" ", " ", " ", " ", "  ", "    ", "\n", "\r\n", " \n ", "\n\n", "  \r\n \n"];

        [NativeTheory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void Lines_and_widths_without_kerning_match_the_managed_wrap(bool hardBreak, bool preserveSpaceRuns)
        {
            var random = new Random(20261231);
            var lines = new khaoz_text_line[512];
            using var native = new NativeFont(DefaultFont.Bytes);
            var options = (hardBreak ? KHAOZ_TEXT_BREAK_LONG_WORDS : 0) |
                (preserveSpaceRuns ? KHAOZ_TEXT_BREAK_KEEP_SPACES : 0);
            foreach (float size in (float[])[12f, 14f, 16.5f, 31f])
            {
                var managed = new ManagedFont(SpriteFont.BakeCpu(DefaultFont.Bytes, size, 1));
                var style = new khaoz_text_style { size = native.EmSize(size), flags = (uint)KHAOZ_TEXT_NO_KERNING };
                Assert.Equal(managed.LineHeight, native.Metrics(style.size).line_height);
                for (int round = 0; round < 250; round++)
                {
                    string text = RandomText(random);
                    // The widths of words and lines are where a rounding difference would move a break.
                    float room = size + random.NextSingle() * size * 20f;
                    foreach (float width in (float[])[room, WidestLine(managed, text, room, hardBreak, preserveSpaceRuns)])
                    {
                        List<string> expected = TextLayout.Wrap(managed, text, width, hardBreak, preserveSpaceRuns);
                        khaoz_text_break_result result = native.Break(text, style, width, options, 0, lines);
                        Assert.Equal(KhaozNative.KHAOZ_TEXT_END, result.next);
                        Assert.Equal(expected, Shown(text, lines.AsSpan(0, (int)result.line_count)));
                        for (int line = 0; line < expected.Count; line++)
                            Assert.Equal(managed.Measure(expected[line]).X, lines[line].width);
                        AssertOnePieceHasTheseLines(native, text, style, width, options, lines.AsSpan(0, expected.Count));
                    }
                }
            }
        }

        [NativeFact]
        public void Breaking_pieces_allocates_nothing()
        {
            using var font = new NativeFont(DefaultFont.Bytes);
            var style = new khaoz_text_style { size = 15 };
            var lines = new khaoz_text_paragraph_line[8];
            var runs = new khaoz_text_run[20];
            khaoz_text_paragraph_result Lay()
            {
                ReadOnlySpan<khaoz_text_piece> pieces =
                [
                    NativeParagraph.Text(font, style, 20, 5), NativeParagraph.Gap(16, 16),
                    NativeParagraph.Text(font, style with { size = 20 }, 26, 8),
                ];
                return NativeParagraph.Break("Cost \uFFFC 12 gold", pieces, 200, 0, 0, lines, runs);
            }
            Lay();
            long before = GC.GetAllocatedBytesForCurrentThread();
            khaoz_text_paragraph_result result = Lay();
            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
            Assert.Equal((1u, 3u), (result.line_count, result.run_count));
        }

        static void AssertOnePieceHasTheseLines(NativeFont font, string text, khaoz_text_style style, float width,
            khaoz_text_break_options options, ReadOnlySpan<khaoz_text_line> expected)
        {
            const khaoz_text_align right = khaoz_text_align.KHAOZ_TEXT_ALIGN_RIGHT;
            Span<khaoz_text_paragraph_line> lines = stackalloc khaoz_text_paragraph_line[expected.Length + 1];
            Span<khaoz_text_run> runs = stackalloc khaoz_text_run[2 * lines.Length + 1];
            Span<khaoz_text_line> aligned = stackalloc khaoz_text_line[expected.Length + 1];
            font.Break(text, style, width, options, right, aligned);
            khaoz_text_paragraph_result result = NativeParagraph.Break(text,
                [NativeParagraph.Text(font, style, 20, text.Length)], width, options, right, lines, runs);
            Assert.Equal(expected.Length, (int)result.line_count);
            Assert.Equal(KhaozNative.KHAOZ_TEXT_END, result.next);
            for (int line = 0; line < expected.Length; line++)
            {
                Assert.Equal(expected[line].width, lines[line].width);
                Assert.Equal(aligned[line].x, lines[line].x);
                Assert.Equal(expected[line].unit_count == 0 ? 0u : 1u, lines[line].run_count);
                if (lines[line].run_count == 0) continue;
                khaoz_text_run run = runs[(int)lines[line].first_run];
                Assert.Equal((expected[line].start, expected[line].unit_count, expected[line].flags, expected[line].width, aligned[line].x),
                    (run.start, run.unit_count, run.flags, run.width, run.x));
            }
        }

        static float WidestLine(ManagedFont font, string text, float room, bool hardBreak, bool preserveSpaceRuns)
        {
            float widest = 0f;
            foreach (string line in TextLayout.Wrap(font, text, room, hardBreak, preserveSpaceRuns))
                widest = MathF.Max(widest, font.Measure(line).X);
            return widest;
        }

        static string RandomText(Random random)
        {
            var text = new StringBuilder();
            for (int word = random.Next(1, 24); word > 0; word--)
                text.Append(random.Next(12) == 0 ? "" : Words[random.Next(Words.Length)]).Append(Gaps[random.Next(Gaps.Length)]);
            return random.Next(2) == 0 ? text.ToString() : text.ToString().Trim();
        }

        static List<string> Shown(string text, ReadOnlySpan<khaoz_text_line> lines)
        {
            var shown = new List<string>();
            foreach (khaoz_text_line line in lines)
            {
                var units = new StringBuilder();
                foreach (char unit in text.AsSpan((int)line.start, (int)line.unit_count))
                {
                    bool repeated = unit == ' ' && units.Length > 0 && units[^1] == ' ';
                    if (!repeated || (line.flags & (uint)KHAOZ_TEXT_COLLAPSE_SPACES) == 0) units.Append(unit);
                }
                shown.Add(units.ToString());
            }
            return shown;
        }
    }
}
