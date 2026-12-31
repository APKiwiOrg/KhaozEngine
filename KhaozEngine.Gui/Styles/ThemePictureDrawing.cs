using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemePictureDrawing(CanvasRows rows)
{
    internal void Draw(ThemeAtlas atlas, in PlacedPicture placed, Vector4 box, float factor, double clock,
        bool steady, float opacity, uint flags, int secondPicture = -1, float share = 0)
    {
        if (opacity <= 0) return;
        ref readonly ThemeAtlasImage image = ref atlas.Image(placed.Picture);
        Vector4 bounds = Place(box, placed, image.Picture, image.Layout, factor);
        if (bounds.Z <= 0 || bounds.W <= 0) return;
        uint texture = rows.Tables.Picture(atlas.Texture(image.Page), linear: false);
        Vector4 uv = image.Frame(clock, steady);
        uint mix = 0;
        if (secondPicture >= 0 && secondPicture != placed.Picture)
        {
            ref readonly ThemeAtlasImage second = ref atlas.Image(secondPicture);
            mix = rows.Tables.PictureMix(second.Frame(clock, steady), share);
        }
        var paint = new CanvasPicturePaint(0, 0, mix, Premultiplied: true);
        Vector4 tint = new(1, 1, 1, opacity);
        Vector4 cuts = image.Layout.Cuts;
        if (cuts == Vector4.Zero && image.Layout.Period == Vector2.Zero)
        {
            rows.Picture(bounds, uv, tint, texture, flags: flags | CanvasRows.Snap, paint: paint);
            return;
        }

        float left = cuts.X / image.Layout.X.Pixels, top = cuts.Y / image.Layout.Y.Pixels;
        var source = new Vector4(left, top, Math.Min(1 - left, cuts.Z / image.Layout.X.Pixels),
            Math.Min(1 - top, cuts.W / image.Layout.Y.Pixels));
        Vector2 tile = image.Layout.Period;
        rows.Frame(bounds, uv, tint, texture, source, cuts, tile, flags | CanvasRows.Snap | (tile != Vector2.Zero ? CanvasRows.RepeatFrame : 0), paint);
    }

    internal void Content(IGpuTexture texture, Vector4 bounds, Vector4 uv, in ThemeContent content, bool linear)
    {
        Vector4 tint = content.Tint;
        tint.W *= content.Opacity;
        if (tint.W > 0)
        {
            uint image = rows.Tables.Picture(texture, linear);
            rows.Picture(bounds, uv, tint, image, flags: CanvasRows.Snap, paint: new(content.Grey, content.Bright));
        }
    }

    internal static Vector4 Place(Vector4 box, in PlacedPicture placed, ThemePicture picture, ThemePictureLayout layout, float factor)
    {
        int column = (int)placed.At % 3, row = (int)placed.At / 3;
        bool ownWidth = placed.Stand == PictureStand.OwnSize || placed.Stand == PictureStand.AlongEdge && column != 1;
        bool ownHeight = placed.Stand == PictureStand.OwnSize || placed.Stand == PictureStand.AlongEdge && row != 1;
        float width = ownWidth ? layout.Inner.X : box.Z;
        float height = ownHeight ? layout.Inner.Y : box.W;
        Vector2 move = placed.Move * factor;
        float x = box.X + (ownWidth ? (box.Z - width) * column * 0.5f : 0) + move.X;
        float y = box.Y + (ownHeight ? (box.W - height) * row * 0.5f : 0) + move.Y;

        ThemeEdges layer = placed.Over, margin = picture.Margin;
        Vector4 margins = layout.Margins;
        float left = MathF.Round(x - (layer.Left - margin.Left) * factor) - margins.X;
        float top = MathF.Round(y - (layer.Top - margin.Top) * factor) - margins.Y;
        float right = (ownWidth ? MathF.Round(x) + width : MathF.Round(x + width + (layer.Right - margin.Right) * factor)) + margins.Z;
        float bottom = (ownHeight ? MathF.Round(y) + height : MathF.Round(y + height + (layer.Bottom - margin.Bottom) * factor)) + margins.W;
        return new(left, top, right - left, bottom - top);
    }
}
