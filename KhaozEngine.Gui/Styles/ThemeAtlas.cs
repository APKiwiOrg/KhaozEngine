using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Gui.Styles;

internal sealed class ThemeAtlas(ThemeAtlasImage[] images, IGpuTexture[] textures, float factor = 1) : IDisposable
{
    internal ref readonly ThemeAtlasImage Image(int picture) => ref images[picture];

    internal IGpuTexture Texture(int page) => textures[page];

    internal ThemePictureLayout Layout(in ThemeAtlasImage image, float desiredFactor) =>
        desiredFactor == factor ? image.Layout : ThemePictureLayout.Create(image.Picture, desiredFactor);

    internal static ThemeAtlas Upload(IGpuDevice device, ThemeAtlasData data)
    {
        var textures = new IGpuTexture[data.Pages.Length];
        int page = 0;
        try
        {
            for (; page < textures.Length; page++)
            {
                ThemeAtlasPixels pixels = data.Pages[page];
                uint width = (uint)pixels.Width, height = (uint)pixels.Height;
                textures[page] = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
                    width, height, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
                device.UpdateTexture(textures[page], pixels.Pixels, 0, 0, width, height);
            }
            return new(data.Images, textures, data.Factor);
        }
        catch (Exception error)
        {
            foreach (IGpuTexture? texture in textures) texture?.Dispose();
            if (page == textures.Length || error is OutOfMemoryException) throw;
            throw data.Pages[page].Source.Refused(ThemeRefusal.PictureUpload, "its atlas texture could not be uploaded.", error);
        }
    }

    public void Dispose()
    {
        foreach (IGpuTexture texture in textures) texture.Dispose();
    }
}
