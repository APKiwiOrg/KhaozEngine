using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Tests.Render3D;

internal static class QuadPictures
{
    internal const string Whole = "KHAOZ_CANVAS_PROBE_WHOLE";

    [DllImport("libc", EntryPoint = "setenv")]
    static extern int SetEnvironment(string key, string value, int overwrite);

    [DllImport("libc", EntryPoint = "unsetenv")]
    static extern int UnsetEnvironment(string key);

    internal static void Way(int selected)
    {
        const string key = "KHAOZ_CANVAS_PROBE_WAY";
        int status = selected < 0 ? UnsetEnvironment(key) : SetEnvironment(key, selected.ToString(), 1);
        if (status != 0) throw new InvalidOperationException("Cannot select the canvas path.");
    }

    internal static void Options(bool compact, bool vertical)
    {
        static void Switch(string key, bool enabled)
        {
            if ((enabled ? UnsetEnvironment(key) : SetEnvironment(key, "1", 1)) != 0)
                throw new InvalidOperationException("Cannot select the canvas experiment.");
        }
        Switch("KHAOZ_CANVAS_PROBE_NO_COMPACT", compact);
        Switch("KHAOZ_CANVAS_PROBE_NO_VERTICAL", vertical);
    }

    internal static void RoundOne()
    {
        if (SetEnvironment(Whole, "3", 1) != 0)
            throw new InvalidOperationException("Cannot select round-one planning.");
    }

    internal static void Exact(bool enabled, bool legacy = false)
    {
        int status = enabled ? SetEnvironment(Whole, legacy ? "2" : "1", 1) : UnsetEnvironment(Whole);
        if (status != 0) throw new InvalidOperationException("Cannot select the canvas comparison path.");
    }

    internal static int Run(IGpuDevice device, string report)
    {
        using var receipt = File.CreateText(report);
        var random = new Random(7341);
        int worstDifference = 0;
        ReadOnlySpan<float> scales = [1, 1.25f, 1.333f, 1.5f, 2, 3];
        const int across = 16, down = 24, pitch = 68;
        using var target = new CanvasBatchSurface(device, across * pitch, down * pitch);
        using var font = new NativeFont(KhaozEngine.Render2D.DefaultFont.Bytes);
        using var canvas = new NativeCanvas(device);
        using var picture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(16, 9,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        byte[] texels = new byte[16 * 9 * 4];
        for (int i = 0; i < texels.Length; i += 4)
        {
            texels[i + 3] = (byte)random.Next(36, 256);
            texels[i] = (byte)random.Next(texels[i + 3]);
            texels[i + 1] = (byte)random.Next(texels[i + 3]);
            texels[i + 2] = (byte)random.Next(texels[i + 3]);
        }
        device.UpdateTexture(picture, texels, 0, 0, 16, 9);

        var rows = new CanvasRows();
        var paint = new Vector4(.82f, .72f, .56f, .68f);
        var border = new Vector4(.36f, .82f, .76f, .62f);
        for (int page = 0; page < scales.Length; page++)
        {
            rows.Clear();
            float scale = scales[page];
            uint filtered = rows.Tables.Picture(picture, true);
            uint point = rows.Tables.Picture(picture, false);
            uint gradient = rows.Tables.Gradient(new(0, 0, 24, 9), [new(0, paint), new(1, border)], false);
            uint radial = rows.Tables.Gradient(new(12, 12, 13, 15), [new(0, paint), new(1, border)], true);
            uint tiled = rows.Tables.Fill(khaoz_canvas_fill_kind.KHAOZ_CANVAS_FILL_SOLID, default,
                [new(0, paint)], filtered, new(1, 2, 7, 6));
            for (int scene = 0; scene < across * down; scene++)
            {
                float frac = (float)random.NextDouble();
                bool turn = scene % 13 == 0, mirror = scene % 11 == 0;
                bool layer = scene % 17 == 0 || turn || mirror;
                bool shape = scene % 4 == 0, fractional = scene % 3 == 0;
                float x = scene % across * pitch + 2, y = scene / across * pitch + 2;
                rows.BeginClip(new(x - 1, y - 1, pitch - 1, pitch - 1));
                rows.BeginTransform(Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(x + frac, y + .33f));
                if (layer)
                {
                    var motion = turn ? Matrix3x2.CreateRotation(.15f, new(9, 8))
                        : mirror ? new Matrix3x2(-1, 0, 0, 1, 20, 0) : Matrix3x2.Identity;
                    rows.BeginLayer(new(-1, -1, 21, 21), .83f, motion, atRest: turn || mirror);
                }
                rows.BeginClip(new(1 + (fractional ? .26f : 0), 1, 18, 18), shape ? new(3, 4, 2, 0) : default,
                    fractional ? 0 : CanvasRows.Snap);

                var rect = new Vector4(frac, .5f, scene % 19 == 0 ? 4 : 17, 14 + frac);
                Vector4 radius = shape ? new(3, 1, 4, 2) : default;
                uint snap = fractional ? 0u : CanvasRows.Snap;
                uint blend = scene % 5 == 0 ? CanvasRows.Additive : 0u;
                switch (scene % 12)
                {
                    case 0:
                    case 1:
                    case 2:
                        float share = scene % 12 == 0 ? 0 : scene % 12 == 1 ? 1 : frac;
                        uint mix = rows.Tables.PictureMix(new(.52f, 0, .47f, 1), share);
                        var state = new CanvasPicturePaint(frac * .3f, frac * .2f - .1f, mix, scene % 7 != 0);
                        uint repeat = scene % 6 == 0 ? CanvasRows.RepeatFrame : 0u;
                        var cuts = scene % 5 < 2 ? new Vector4(3, 0, 3, 0) : new(3, 2, 3, 2);
                        var uvCuts = scene % 5 < 2 ? new Vector4(.2f, 0, .25f, 0) : new(.2f, .25f, .25f, .2f);
                        rows.Frame(rect, new(0, 0, .48f, 1), paint, scene % 16 == 0 ? point : filtered,
                            uvCuts, cuts, new(frac * 7 + 1, frac * 6 + 1), snap | repeat | blend, state);
                        break;
                    case 3:
                        rows.Picture(rect, new(0, 0, 1, 1), paint, filtered, radius, blend | snap);
                        break;
                    case 4:
                    case 5:
                        rows.Box(rect, paint, radius, scene % 4 == 0 ? 0 : frac + .8f, border, snap | blend,
                            scene % 12 == 5 ? gradient : 0);
                        break;
                    case 6:
                        rows.BoxMix(rect, radius, paint, border, radial, tiled, frac);
                        break;
                    case 7:
                    case 8:
                        rows.Shadow(rect, radius, paint, new(.3f, .8f), .4f, scene % 5 == 0 ? 0 : 1 + frac,
                            snap | blend | (scene % 12 == 7 ? CanvasRows.KnockoutShadow : CanvasRows.InsetShadow));
                        break;
                    case 9:
                        rows.Arc(new(9, 8), new(4, 8, frac, MathF.PI), paint, gradient, blend);
                        break;
                    case 10:
                        rows.Triangle(new(new(1, 2), new(0, 0), paint), new(new(16, 5), new(1, 0), border),
                            new(new(3, 16), new(0, 1), paint), filtered, blend);
                        break;
                    case 11:
                        rows.Text(font, "HG", new(1 + frac, 1), new khaoz_text_style { size = 9 }, paint,
                            new(.6f, border), new CanvasTextShadow(new(.8f, 1), .7f, border), blend);
                        break;
                }
                if (scene % 23 == 2)
                {
                    var copyFlags = snap | (uint)khaoz_canvas_flags.KHAOZ_CANVAS_PICTURE_PREMULTIPLIED;
                    rows.Picture(new(2, 3, 16 / scale, 9 / scale), new(0, 0, 1, 1),
                        scene % 2 == 0 ? Vector4.One : border, point, flags: copyFlags | blend);
                }
                rows.EndClip();
                if (layer) rows.EndLayer();
                rows.EndTransform();
                rows.EndClip();
            }

            byte[] reference = Render(true);
            byte[] optimized = Render(false);
            int max = 0, changes = 0, worst = 0;
            for (int i = 0; i < optimized.Length; i++)
            {
                int difference = Math.Abs(reference[i] - optimized[i]);
                if (difference > 0) changes++;
                if (difference <= max) continue;
                max = difference;
                worst = i;
            }
            int sx = worst / 4 % target.Width, sy = worst / 4 / target.Width;
            int cell = sy / pitch * across + sx / pitch;
            receipt.WriteLine($"{scale}: {across * down} scenes, max {max}/255, {changes} channels differ, worst scene {cell} at ({sx},{sy}) channel {worst % 4}: {reference[worst]} -> {optimized[worst]}");
            receipt.Flush();
            worstDifference = Math.Max(worstDifference, max);
        }

        return worstDifference;

        byte[] Render(bool exact)
        {
            Exact(exact);
            target.Record(() =>
            {
                target.Commands.ClearColorTarget(0, Color.FromBytes(0, 0, 0, 0));
                canvas.Record(target.Commands, target.Framebuffer, rows);
            });
            device.WaitForIdle();
            return target.Read();
        }
    }
}
