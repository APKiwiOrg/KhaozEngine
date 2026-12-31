using System.Numerics;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeParagraphDrawing(CanvasRows rows)
{
    private readonly ThemeIconDrawing _icons = new(rows);
    private readonly ThemePictureDrawing _pictures = new(rows);

    internal void Paragraph(ThemeAssets assets, in ThemeBox box, ThemeParagraph paragraph, Vector4 bounds,
        ThemeTextAnchor anchor = ThemeTextAnchor.TopLeft, int maxLines = int.MaxValue, bool dots = false)
    {
        if (bounds.Z <= 0 || bounds.W <= 0) return;
        Vector2 measured = paragraph.Measure(assets, bounds.Z, maxLines, dots);
        CanvasParagraphLines lines = paragraph.Lines;
        if (lines.Count == 0) return;

        float factor = assets.Factor;
        Vector4 clip = ThemeTextFormat.Bounds(bounds + new Vector4(box.Move, 0, 0), factor);
        float horizontal = ((int)anchor % 3) * 0.5f;
        float vertical = ((int)anchor / 3) * 0.5f;
        rows.BeginClip(clip);
        for (int run = 0; run < lines.Count; run++)
        {
            int index = lines.Piece(run);
            ref readonly ThemeParagraphPiece piece = ref paragraph.Piece(index);
            Vector2 position = lines.Position(run);
            position.X += (clip.Z - lines.LineWidth(run)) * horizontal;
            position.Y += (clip.W - measured.Y * factor) * vertical;
            ref readonly CanvasParagraphPart part = ref paragraph.Part(index);
            if (part.Font is { } font)
            {
                ref readonly TextLook look = ref assets.Styles.Look(piece.Style);
                Vector4 ink = piece.Color ?? ThemeTextDrawing.NamedInk(assets.Styles, box, look);
                if (ink.W <= 0) continue;
                position = new(ThemeTextFormat.Pixels((double)position.X + clip.X, 1),
                    ThemeTextFormat.Pixels((double)position.Y + clip.Y, 1));
                lines.Record(rows, font, part.Format, paragraph.Value, run, position, ink,
                    ThemeTextFormat.Outline(look, factor, ink.W), ThemeTextFormat.Shadow(look, factor, ink.W, position));
            }
            else
            {
                Vector2 topLeft = new Vector2(bounds.X, bounds.Y) + position / factor;
                if (piece.Symbol is { } icon)
                    _icons.Icon(assets, box, icon, topLeft, piece.Size.X);
                else if (piece.Texture is { } texture)
                    _pictures.Content(texture, ThemePixels.Bounds(new(topLeft + box.Move, piece.Size.X, piece.Size.Y), factor),
                        piece.Uv, ThemeDrawing.ContentPaint(assets.Styles, box), linear: false);
            }
        }
        rows.EndClip();
    }
}
