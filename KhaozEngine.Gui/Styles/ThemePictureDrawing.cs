using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemePictureDrawing(CanvasRows rows)
{
    internal void Draw(ThemeAtlas atlas, in PlacedPicture placed, Vector4 box, float factor, double clock,
        bool steady, float opacity, uint flags, int secondPicture = -1, float share = 0, Vector4? callerTint = null)
    {
        if (opacity <= 0) return;
        ref readonly ThemeAtlasImage image = ref atlas.Image(placed.Picture);
        ThemePictureLayout layout = atlas.Layout(image, factor);
        Vector4 bounds = Place(box, placed, image.Picture, layout, factor);
        if (bounds.Z <= 0 || bounds.W <= 0) return;
        Vector4 uv = image.Frame(clock, steady);
        uint mix = 0;
        if (secondPicture >= 0 && secondPicture != placed.Picture)
        {
            ref readonly ThemeAtlasImage second = ref atlas.Image(secondPicture);
            mix = rows.Tables.PictureMix(second.Frame(clock, steady), share);
        }
        var paint = new CanvasPicturePaint(0, 0, mix, Premultiplied: true);
        Vector4 tint = ThemeBoxPaint.WithAlpha(callerTint ?? Vector4.One, opacity);
        ThemePictureLayout raster = image.Raster ?? image.Layout;
        Vector4 cuts = layout.Cuts;
        Vector2 tile = layout.Period;
        if (image.Picture.Parts == 1 || cuts == Vector4.Zero && tile == Vector2.Zero)
        {
            bool linear = bounds.Z != raster.X.Pixels || bounds.W != raster.Y.Pixels;
            uint texture = rows.Tables.Picture(atlas.Texture(image.Page), linear);
            rows.Picture(bounds, uv, tint, texture, flags: flags | CanvasRows.Snap, paint: paint);
            return;
        }

        uint frame = rows.Tables.Picture(atlas.Texture(image.Page), raster != layout ||
            Stretches(bounds.Z, layout.X, tile.X) || Stretches(bounds.W, layout.Y, tile.Y));
        Vector4 stored = raster.Cuts;
        float left = stored.X / raster.X.Pixels, top = stored.Y / raster.Y.Pixels;
        var source = new Vector4(left, top, Math.Min(1 - left, stored.Z / raster.X.Pixels),
            Math.Min(1 - top, stored.W / raster.Y.Pixels));
        rows.Frame(bounds, uv, tint, frame, source, cuts, tile, flags | CanvasRows.Snap | (tile != Vector2.Zero ? CanvasRows.RepeatFrame : 0), paint);
    }

    private static bool Stretches(float size, ThemePictureAxis axis, float repeat) =>
        size < axis.CutStart + axis.CutEnd || repeat == 0 && size != axis.Pixels;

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
        float left = ThemePixels.Round(x - (layer.Left - margin.Left) * factor) - margins.X;
        float top = ThemePixels.Round(y - (layer.Top - margin.Top) * factor) - margins.Y;
        float right = (ownWidth ? ThemePixels.Round(x) + width : ThemePixels.Round(x + width + (layer.Right - margin.Right) * factor)) + margins.Z;
        float bottom = (ownHeight ? ThemePixels.Round(y) + height : ThemePixels.Round(y + height + (layer.Bottom - margin.Bottom) * factor)) + margins.W;
        return new(left, top, right - left, bottom - top);
    }
}
