using System.Numerics;

namespace KhaozEngine.Gui.Styles;

internal static class ThemeBarClip
{
    internal static Vector4 Bounds(Vector4 box, float right, in StyleLook look, ThemeTable table, ThemeAtlas atlas, float factor)
    {
        float border = ThemePixels.Round(look.Border.Outside * factor);
        Vector3 reach = new(box.X - border, box.Y - border, box.Y + box.W + border);
        foreach (ThemeShadow shadow in table.Shadows(look.Shadow))
        {
            float spread = (shadow.Spread + 2 * shadow.Soft) * factor;
            Vector2 offset = shadow.Offset * factor;
            Include(ref reach, box.X + offset.X - spread, box.Y + offset.Y - spread, box.Y + box.W + offset.Y + spread);
        }
        IncludePictures(ref reach, box, table, look.Picture, atlas, factor);
        IncludePictures(ref reach, box, table, look.Cover, atlas, factor);
        IncludePictures(ref reach, box, table, look.Light, atlas, factor);
        float left = ThemePixels.Round(reach.X - 1), top = ThemePixels.Round(reach.Y - 1);
        return new(left, top, System.Math.Max(0, right - left), ThemePixels.Round(reach.Z + 1) - top);
    }

    private static void IncludePictures(ref Vector3 reach, Vector4 box, ThemeTable table, ThemeRun run, ThemeAtlas atlas, float factor)
    {
        foreach (ref readonly PlacedPicture placed in table.Pictures(run))
        {
            ref readonly ThemeAtlasImage image = ref atlas.Image(placed.Picture);
            Vector4 bounds = ThemePictureDrawing.Place(box, placed, image.Picture, atlas.Layout(image, factor), factor);
            Include(ref reach, bounds.X, bounds.Y, bounds.Y + bounds.W);
        }
    }

    private static void Include(ref Vector3 reach, float left, float top, float bottom) =>
        reach = new(System.Math.Min(reach.X, left), System.Math.Min(reach.Y, top), System.Math.Max(reach.Z, bottom));
}
