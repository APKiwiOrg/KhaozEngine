using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render2D;

public sealed class CanvasTextRowTests
{
    static readonly Vector4 Ink = new(1, 0.9f, 0.8f, 1), Dark = new(0.1f, 0, 0, 1), Clear = new(1, 1, 1, 0);

    [NativeFact]
    public void A_shadow_and_an_outline_lie_under_the_whole_text_and_share_it()
    {
        khaoz_canvas_row[] rows = Rows(new CanvasTextOutline(2, Dark), new CanvasTextShadow(new Vector2(1, 3), 4, Dark));
        Assert.Equal([(6f, 10f, 2f, 4f), (5f, 7f, 2f, 0f), (5f, 7f, 0f, 0f)],
            rows.Select(row => (row.bounds[0], row.bounds[1], row.parameters[0], row.parameters[1])));
        Assert.Equal([Dark.X, Dark.X, Ink.X], rows.Select(row => row.color[0]));
        Assert.All(rows, row => Assert.Equal(1u, row.data));
    }

    [NativeFact]
    public void An_outline_or_a_shadow_that_would_not_show_is_no_row()
    {
        Assert.Single(Rows(default, default));
        Assert.Single(Rows(new CanvasTextOutline(0, Dark), new CanvasTextShadow(Vector2.One, 3, Clear)));
        khaoz_canvas_row[] rows = Rows(new CanvasTextOutline(2, Clear), new CanvasTextShadow(Vector2.One, 3, Dark));
        Assert.Equal([0f, 0f], rows.Select(row => row.parameters[0]));
    }

    [NativeFact]
    public void A_new_frame_starts_its_text_table_at_the_first_unit()
    {
        using var font = new NativeFont(DefaultFont.Bytes);
        using var rows = new CanvasRows();
        var style = new khaoz_text_style { size = 14 };
        rows.Text(font, "Previous", Vector2.Zero, style, Ink);
        rows.Clear();
        rows.Text(font, "Current", Vector2.Zero, style, Ink);

        Assert.Equal("Current", new string(rows.Tables.Units));
        Assert.Equal(0u, rows.Tables.Texts[0].start);
        Assert.Equal(1u, rows.Written[0].data);
    }

    [NativeFact]
    public void A_growing_list_keeps_its_rows_and_tables()
    {
        const int count = 300;
        using var font = new NativeFont(DefaultFont.Bytes);
        using var rows = new CanvasRows();
        for (int i = 0; i < count; i++)
        {
            uint fill = rows.Tables.Gradient(new Vector4(i), [new(0, Ink), new(1, Dark)], radial: false);
            rows.BoxMix(new Vector4(i), default, Ink, Dark, fill, 0, 0.5f);
            rows.Text(font, $"text {i}", new Vector2(i), new khaoz_text_style { size = i + 1 }, Ink);
        }

        Assert.Equal(2 * count, rows.Written.Length);
        for (int i = 0; i < count; i++)
        {
            khaoz_canvas_row box = rows.Written[2 * i], line = rows.Written[2 * i + 1];
            Assert.Equal((i, 0.5f), (box.bounds[0], box.parameters[1]));
            Assert.Equal(i, rows.Tables.Fills[(int)box.fill - 1].geometry[0]);
            Assert.Equal(i, line.bounds[0]);
            khaoz_canvas_text text = rows.Tables.Texts[(int)line.data - 1];
            Assert.Equal(i + 1, text.style.size);
            Assert.Equal($"text {i}", new string(rows.Tables.Units.Slice((int)text.start, (int)text.unit_count)));
        }
    }

    [NativeFact]
    public void A_paragraph_can_resume_inside_a_piece()
    {
        using var font = new NativeFont(DefaultFont.Bytes);
        const string text = "intro tail";
        const uint start = 6;
        Span<khaoz_text_paragraph_line> lines = stackalloc khaoz_text_paragraph_line[2];
        Span<khaoz_text_run> runs = stackalloc khaoz_text_run[2];
        khaoz_text_piece piece = NativeParagraph.Text(font, new khaoz_text_style { size = 14 }, 16, text.Length);
        var result = NativeParagraph.Break(text, [piece], 240,
            khaoz_text_break_options.KHAOZ_TEXT_BREAK_NO_WRAP, khaoz_text_align.KHAOZ_TEXT_ALIGN_LEFT,
            lines, runs, start);
        Assert.Equal(1u, result.run_count);
        Assert.Equal(start, runs[0].start);
        Assert.Equal(4u, runs[0].unit_count);
    }

    static khaoz_canvas_row[] Rows(CanvasTextOutline outline, CanvasTextShadow shadow)
    {
        using var font = new NativeFont(DefaultFont.Bytes);
        using var rows = new CanvasRows();
        rows.Text(font, "Text", new Vector2(5, 7), new khaoz_text_style { size = 14 }, Ink, outline, shadow);
        return rows.Written.ToArray();
    }
}
