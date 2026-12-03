using System;

namespace KhaozEngine.Windowing
{
    /// <summary>An already-decoded, tightly packed RGBA8 image for <see cref="AppWindow.SetIcon"/>.</summary>
    public readonly struct WindowIcon
    {
        /// <summary>Tightly-packed RGBA8 pixels, row-major, top-left origin (length = Width*Height*4).</summary>
        public byte[] Pixels { get; }
        /// <summary>Icon width in pixels.</summary>
        public int Width { get; }
        /// <summary>Icon height in pixels.</summary>
        public int Height { get; }

        public WindowIcon(byte[] pixels, int width, int height)
        {
            ArgumentNullException.ThrowIfNull(pixels);
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "width/height must be positive.");
            int expected = width * height * 4;
            if (pixels.Length != expected)
                throw new ArgumentException($"pixels length {pixels.Length} != width*height*4 ({expected}).", nameof(pixels));
            Pixels = pixels; Width = width; Height = height;
        }
    }
}
