using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using StbTrueTypeSharp;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D.Internal;

namespace KhaozEngine.Render2D
{
    internal sealed class GlyphInfo
    {
        // Ax/Ay/W/H/XOff/YOff are in ATLAS texels (the supersampled raster); the dest quad is scaled down by
        // SpriteFont.RenderScale at draw time. Advance is in LOGICAL pixels (already divided by the bake
        // density), so layout/measurement is identical regardless of density.
        public int Ax, Ay, W, H, XOff, YOff;
        public float Advance;
    }

    /// <summary>The CPU-side result of rasterizing a font: a device-free atlas + glyph table + metrics.</summary>
    internal sealed class BakedFont
    {
        public byte[] Atlas = Array.Empty<byte>();
        public int AtlasW, AtlasH;
        public float Ascent;       // logical pixels
        public float LineHeight;   // logical pixels
        public float RenderScale;  // 1 / density (atlas texels -> logical pixels)
        public Dictionary<char, GlyphInfo> Glyphs = new();
    }

    /// <summary>
    /// A bitmap font rasterized at load time from a TrueType file (stb_truetype) into a single atlas.
    /// A borrowed view from <c>DpiFont.Bind</c> keeps its identity while resolving the owner's current atlas.
    /// Draw with <see cref="SpriteBatch.DrawString(KhaozEngine.Render2D.SpriteFont, string, System.Numerics.Vector2, KhaozEngine.Primitives.Color)"/>.
    /// <para>
    /// A bake <c>density</c> rasterizes the atlas at <c>pixelHeight * density</c> while reporting all layout
    /// metrics (<see cref="Measure(string)"/>, <see cref="LineHeight"/>, glyph advances) at the logical <c>pixelHeight</c>.
    /// The extra texel density stays crisp when a viewport upscales the text to a higher-resolution framebuffer;
    /// the integer <c>oversample</c> factor (2-3 covers typical HiDPI / design-viewport upscales) is the coarse
    /// form, and a fractional density set to the exact device-pixel scale draws 1:1 (see <see cref="DpiFont"/>,
    /// which bakes at the live DPI scale and re-bakes only when that scale changes).
    /// <c>oversample == 1</c> / <c>density == 1</c> is the original pixel-for-pixel bake.
    /// </para>
    /// </summary>
    public sealed class SpriteFont : IDisposable, ITextMeasurer
    {
        readonly Texture2D? _atlas;
        readonly int _atlasW, _atlasH;
        readonly float _ascent, _lineHeight, _renderScale;
        readonly Dictionary<char, GlyphInfo> _glyphs = new();
        readonly Func<SpriteFont>? _source;

        internal SpriteBatch? Surface { get; set; }
        internal CanvasFontSource? CanvasSource { get; }

        internal SpriteFont(CanvasFontSource source, SpriteBatch surface)
        {
            CanvasSource = source;
            Surface = surface;
        }

        internal Texture2D Atlas => Resolve()._atlas!;
        internal int AtlasW => Resolve()._atlasW;
        internal int AtlasH => Resolve()._atlasH;
        internal float Ascent => CanvasSource?.Get().Ascent ?? Resolve()._ascent;
        /// <summary>Atlas-texel -> logical-pixel scale (1 / density); applied to the glyph dest quad.</summary>
        internal float RenderScale => Resolve()._renderScale;
        internal Dictionary<char, GlyphInfo> Glyphs => Resolve()._glyphs;

        /// <summary>Recommended line advance, in logical pixels (independent of the bake density).</summary>
        public float LineHeight => CanvasSource?.Get().LineHeight ?? Resolve()._lineHeight;

        SpriteFont(Texture2D atlas, int aw, int ah, float ascent, float lineHeight, float renderScale)
        {
            _atlas = atlas; _atlasW = aw; _atlasH = ah; _ascent = ascent;
            _lineHeight = lineHeight; _renderScale = renderScale;
        }

        /// <summary>DpiFontBindingTests supplies literal atlas metrics to isolate binding from rasterizer output.</summary>
        internal static SpriteFont CreateForTests(Texture2D atlas, int width, int height,
            float ascent, float lineHeight, float renderScale) =>
            new(atlas, width, height, ascent, lineHeight, renderScale);

        SpriteFont(Func<SpriteFont> source, SpriteBatch? surface) { _source = source; Surface = surface; }

        internal static SpriteFont CreateBound(Func<SpriteFont> source, SpriteBatch? surface = null) => new(source, surface);

        // Retained controls keep the view's identity. A text operation resolves one physical font so its
        // metrics, glyphs and atlas all come from the same density snapshot.
        internal SpriteFont Resolve() => _source is null ? this : _source();

        /// <summary>
        /// The visible substitute for any codepoint outside the baked coverage: unbaked codepoints measure
        /// and draw as this glyph ('?', always in the baked ASCII range) instead of silently dropping, so
        /// layout and rendering agree and missing coverage shows up on screen. Control characters (e.g.
        /// '\n', '\t') are the exception: they resolve to nothing and stay zero-width.
        /// </summary>
        public const char FallbackChar = '?';

        /// <summary>
        /// Width/height (pixels) the string occupies at the baked size. Codepoints outside the baked
        /// coverage measure as <see cref="FallbackChar"/> (control characters stay zero-width), matching
        /// what <see cref="SpriteBatch.DrawString(KhaozEngine.Render2D.SpriteFont, string, System.Numerics.Vector2, KhaozEngine.Primitives.Color)"/> draws.
        /// </summary>
        public Vector2 Measure(string text) => Measure(text.AsSpan());

        /// <summary>As <see cref="Measure(string)"/>, but genuinely allocation-free: <see cref="MeasureWidth"/>
        /// walks a span directly, so a caller measuring a candidate that may be thrown away (e.g.
        /// <see cref="TextLayout.Wrap"/>) never allocates a string just to measure it.</summary>
        public Vector2 Measure(ReadOnlySpan<char> text)
        {
            if (CanvasSource is { } source) return source.Get().Measure(text);
            SpriteFont font = Resolve();
            return new Vector2(MeasureWidth(font._glyphs, text), font._lineHeight);
        }

        /// <summary>The advance-sum width of <paramref name="text"/> under the shared measure/draw glyph
        /// resolution (<see cref="ResolveGlyph"/>), so metrics always agree with rendering.</summary>
        internal static float MeasureWidth(Dictionary<char, GlyphInfo> glyphs, ReadOnlySpan<char> text)
        {
            float w = 0;
            for (int i = 0; i < text.Length; i++)
            {
                GlyphInfo? g = ResolveGlyph(glyphs, text, ref i);
                if (g != null) w += g.Advance;
            }
            return w;
        }

        /// <summary>
        /// Resolve the glyph for the char at <paramref name="i"/>: the baked glyph when covered, null for a
        /// control character (zero-width, never substituted), otherwise the <see cref="FallbackChar"/> glyph.
        /// A surrogate pair advances <paramref name="i"/> past the low half so an astral codepoint resolves
        /// to ONE fallback glyph, not two. The single lookup path shared by <see cref="Measure(string)"/> and
        /// <see cref="SpriteBatch.DrawString(KhaozEngine.Render2D.SpriteFont, string, System.Numerics.Vector2, KhaozEngine.Primitives.Color, float)"/>.
        /// Takes a span (a <c>string</c> argument converts implicitly) so callers measuring a slice of a larger
        /// buffer - not a whole standalone string - don't need to allocate a substring first.
        /// </summary>
        internal static GlyphInfo? ResolveGlyph(Dictionary<char, GlyphInfo> glyphs, ReadOnlySpan<char> text, ref int i)
        {
            char c = text[i];
            if (glyphs.TryGetValue(c, out GlyphInfo? g)) return g;
            if (char.IsControl(c)) return null;
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
            return glyphs.TryGetValue(FallbackChar, out GlyphInfo? f) ? f : null;
        }

        public void Dispose()
        {
            // A bound view borrows its owner's cached fonts. Only physical fonts own an atlas.
            _atlas?.Dispose();
        }

        internal static SpriteFont Build(IGpuDevice gd, byte[] ttf, float pixelHeight, int oversample = 1) =>
            Build(gd, ttf, pixelHeight, (float)Math.Max(1, oversample));

        internal static SpriteFont Build(IGpuDevice gd, byte[] ttf, float pixelHeight, float density)
        {
            BakedFont baked = BakeCpu(ttf, pixelHeight, density);
            var tex = gd.Factory.CreateTexture(GpuTextureDescription.Texture2D(
                (uint)baked.AtlasW, (uint)baked.AtlasH, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
            gd.UpdateTexture(tex, baked.Atlas, 0, 0, (uint)baked.AtlasW, (uint)baked.AtlasH);

            // gd-carrying wrapper: a DpiFont rebake evicts and disposes the previous scale's SpriteFont (and this
            // atlas) mid-life, while a fresh atlas upload may still be queued on the device, so the wrapper's
            // Dispose drains the device before freeing the handle (see Texture2D's gd-carrying ctor).
            var font = new SpriteFont(new Texture2D(gd, tex, baked.AtlasW, baked.AtlasH, ownsHandle: true),
                baked.AtlasW, baked.AtlasH, baked.Ascent, baked.LineHeight, baked.RenderScale);
            foreach (var kv in baked.Glyphs) font.Glyphs[kv.Key] = kv.Value;
            return font;
        }

        /// <summary>The coarse integer-oversample form of <see cref="BakeCpu(byte[], float, float)"/>.</summary>
        internal static BakedFont BakeCpu(byte[] ttf, float pixelHeight, int oversample) =>
            BakeCpu(ttf, pixelHeight, (float)Math.Max(1, oversample));

        /// <summary>Default baked coverage: printable ASCII (U+0020..U+007E), then Latin-1 Supplement and
        /// Latin Extended-A (U+00A0..U+017F) so accented Western/Central European text renders out of the
        /// box. Codepoints the face has no outline for are skipped at bake time (no empty boxes) and resolve
        /// to <see cref="FallbackChar"/> at measure/draw time, like anything else outside the coverage.</summary>
        static readonly (int First, int Last)[] BakedRanges = { (0x20, 0x7E), (0xA0, 0x17F) };

        /// <summary>
        /// Rasterizes the default coverage (<see cref="BakedRanges"/>: printable ASCII plus Latin-1 Supplement
        /// and Latin Extended-A) into a single device-free RGBA atlas (white with the coverage in alpha) and
        /// reports logical-pixel metrics. The atlas is baked at <paramref name="pixelHeight"/>
        /// * <paramref name="density"/>; advances/line height/ascent are divided back down so layout is identical at
        /// any density. A fractional density (e.g. the exact device-pixel scale) is supported; it is clamped to a
        /// floor of 1 so the atlas is never baked below the logical density. The atlas width is fixed at 512; its
        /// height grows past the 256 floor when the raster needs the room (ASCII packs first, in the same order as
        /// the original ASCII-only bake, so those glyphs keep their historical atlas cells). No GPU device
        /// required, so it is unit-testable headless.
        /// </summary>
        internal static unsafe BakedFont BakeCpu(byte[] ttf, float pixelHeight, float density)
        {
            if (density < 1f) density = 1f;
            var handle = GCHandle.Alloc(ttf, GCHandleType.Pinned);
            try
            {
                byte* p = (byte*)handle.AddrOfPinnedObject();
                var info = new StbTrueType.stbtt_fontinfo();
                StbTrueType.stbtt_InitFont(info, p, StbTrueType.stbtt_GetFontOffsetForIndex(p, 0));
                float scale = StbTrueType.stbtt_ScaleForPixelHeight(info, pixelHeight * density);
                float k = 1f / density; // atlas (supersampled) -> logical pixels
                int ascent, descent, lineGap;
                StbTrueType.stbtt_GetFontVMetrics(info, &ascent, &descent, &lineGap);
                float lineHeight = (ascent - descent + lineGap) * scale * k;

                // Pass 1: pack glyph boxes (atlas texels) and record metrics; learn the needed atlas height.
                const int aw = 512;
                int penX = 2, penY = 2, rowH = 0;
                var glyphs = new Dictionary<char, GlyphInfo>();
                foreach ((int first, int last) in BakedRanges)
                    for (int cp = first; cp <= last; cp++)
                    {
                        if (StbTrueType.stbtt_FindGlyphIndex(info, cp) == 0) continue; // face lacks it: fallback at draw time
                        int x0, y0, x1, y1;
                        StbTrueType.stbtt_GetCodepointBitmapBox(info, cp, scale, scale, &x0, &y0, &x1, &y1);
                        int gw = x1 - x0, gh = y1 - y0;
                        if (penX + gw + 2 > aw) { penX = 2; penY += rowH + 2; rowH = 0; }
                        int adv, lsb;
                        StbTrueType.stbtt_GetCodepointHMetrics(info, cp, &adv, &lsb);
                        glyphs[(char)cp] = new GlyphInfo { Ax = penX, Ay = penY, W = gw, H = gh, XOff = x0, YOff = y0, Advance = adv * scale * k };
                        penX += gw + 2; rowH = Math.Max(rowH, gh);
                    }
                int ah = Math.Max(256, penY + rowH + 2);

                // Pass 2: rasterize each glyph into the allocated atlas at its packed position.
                byte[] atlas = new byte[aw * ah * 4];
                foreach (var kv in glyphs)
                {
                    GlyphInfo g = kv.Value;
                    if (g.W <= 0 || g.H <= 0) continue;
                    byte[] tmp = new byte[g.W * g.H];
                    fixed (byte* op = tmp)
                        StbTrueType.stbtt_MakeCodepointBitmap(info, op, g.W, g.H, g.W, scale, scale, kv.Key);
                    for (int yy = 0; yy < g.H; yy++)
                        for (int xx = 0; xx < g.W; xx++)
                        {
                            byte cov = tmp[yy * g.W + xx];
                            int ai = ((g.Ay + yy) * aw + (g.Ax + xx)) * 4;
                            atlas[ai] = 255; atlas[ai + 1] = 255; atlas[ai + 2] = 255; atlas[ai + 3] = cov;
                        }
                }

                return new BakedFont
                {
                    Atlas = atlas,
                    AtlasW = aw,
                    AtlasH = ah,
                    Ascent = ascent * scale * k,
                    LineHeight = lineHeight,
                    RenderScale = k,
                    Glyphs = glyphs,
                };
            }
            finally { handle.Free(); }
        }
    }
}
