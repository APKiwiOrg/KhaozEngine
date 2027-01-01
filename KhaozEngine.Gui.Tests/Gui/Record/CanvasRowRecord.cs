using System;
using System.Text;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D.Internal;
using static KhaozEngine.Native.Interop.khaoz_canvas_flags;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;

namespace KhaozEngine.Tests.Gui;

/// <summary>Writes canvas rows as text. The short form leaves out every field whose bits are all zero.</summary>
internal sealed class CanvasRowRecord(CanvasRecordNames names, bool shortForm = false)
{
    internal int Rows { get; private set; }
    internal int Groups { get; private set; }

    internal void BeginCase() => Groups = 0;

    internal void Group(StringBuilder output, CanvasRows rows)
    {
        names.Update();
        Groups++;
        output.Append("group=").Append(Groups).Append('\n');
        foreach (ref readonly var row in rows.Written)
        {
            Write(output, rows.Tables, row);
            Rows++;
        }
    }

    private void Write(StringBuilder output, CanvasTables tables, in khaoz_canvas_row row)
    {
        output.Append("kind=").Append((khaoz_canvas_kind)row.kind).Append("\tflags=").Append(row.flags);
        Field(output, "bounds", row.bounds);
        Field(output, "radii", row.radii);
        Field(output, "color", row.color);
        Field(output, "parameters", row.parameters);
        Field(output, "extra", row.extra);
        if (row.fill != 0)
            Fill(output, tables, row.fill, "fill", row.data);

        var kind = (khaoz_canvas_kind)row.kind;
        if (row.data != 0)
        {
            if (kind == KHAOZ_CANVAS_TEXT)
                Text(output, tables, row.data);
            else if (kind == KHAOZ_CANVAS_BOX && (row.flags & (uint)KHAOZ_CANVAS_BOX_MIX) != 0)
                Fill(output, tables, row.data, "second-fill", picture: 0u);
            else if (kind is KHAOZ_CANVAS_FRAME or KHAOZ_CANVAS_PICTURE or KHAOZ_CANVAS_TRIANGLES or KHAOZ_CANVAS_LAYER_BEGIN)
                Picture(output, tables, row.data, "picture", row.parameters);
            else
                throw new InvalidOperationException($"Unmapped canvas data on {kind}.");
        }
        output.Append('\n');
    }

    private void Field(StringBuilder output, string name, ReadOnlySpan<float> values)
    {
        if (shortForm && RecordBits.AreEmpty(values)) return;
        output.Append('\t').Append(name).Append('=');
        RecordBits.Fields(output, values);
    }

    private void Picture(StringBuilder output, CanvasTables tables, uint number, string field, ReadOnlySpan<float> uv)
    {
        ref readonly var picture = ref tables.Pictures[(int)number - 1];
        output.Append('\t').Append(field).Append('=').Append(names.Picture(picture.texture, uv))
            .Append(",sampler=").Append(picture.sampler).Append(",reserved=").Append(picture.reserved);
    }

    private void Text(StringBuilder output, CanvasTables tables, uint number)
    {
        ref readonly var text = ref tables.Texts[(int)number - 1];
        output.Append("\tfont=").Append(names.Font(text.font))
            .Append("\tsize=").Append(RecordBits.Float(text.style.size))
            .Append("\tspacing=").Append(RecordBits.Float(text.style.spacing))
            .Append("\tthicken=").Append(RecordBits.Float(text.style.thicken))
            .Append("\ttext-flags=").Append(text.style.flags).Append("\tutf16=");
        RecordBits.Units(output, tables.Units.Slice((int)text.start, (int)text.unit_count));
    }

    private void Fill(StringBuilder output, CanvasTables tables, uint number, string field, uint picture)
    {
        ref readonly var fill = ref tables.Fills[(int)number - 1];
        output.Append('\t').Append(field).Append('=').Append((khaoz_canvas_fill_kind)fill.kind)
            .Append(",stops=").Append(fill.stop_count).Append(",reserved=").Append(fill.reserved);
        Field(output, field + "-geometry", fill.geometry);
        Field(output, field + "-tile", fill.tile);
        Field(output, field + "-offsets", fill.offsets);
        Field(output, field + "-colors", fill.colors);
        if (fill.picture != 0)
            Picture(output, tables, fill.picture, field + "-picture", fill.geometry);
        if ((khaoz_canvas_fill_kind)fill.kind == khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_PICTURE_MIX)
            Picture(output, tables, picture, field + "-mix", fill.geometry);
    }
}
