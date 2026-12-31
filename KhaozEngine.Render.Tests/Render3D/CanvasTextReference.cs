using System;
using System.Numerics;

namespace KhaozEngine.Tests.Render3D;

/// <summary>
/// Expected pixels of text: each outline, 16 by 16 samples a pixel, on the nearest quarter pixel across and with the
/// baseline on a whole one.
/// </summary>
internal sealed class CanvasTextReference(FontOutlines font, int width, int height)
{
    const int Samples = 16;
    // So little below halfway still goes on to the next place.
    const double Tie = 1.0 / 256;

    internal Vector4[] Pixels { get; } = new Vector4[width * height];

    internal void Text(string text, Vector2 place, float size, Vector4 color, Vector2 scale, Vector2 move,
        float opacity = 1, bool additive = false, Func<Vector2, bool>? clip = null)
    {
        var group = new Vector4[width * height];
        double unit = size / (double)(font.Ascent - font.Descent);
        double pen = 0;
        int baseline = (int)Math.Floor((place.Y + font.Ascent * unit) * scale.Y + move.Y + Tie + 0.5);
        foreach (char character in text)
        {
            int letter = font.Letter(character);
            double left = Math.Floor(((place.X + pen) * scale.X + move.X + Tie) * 4 + 0.5) / 4;
            Letter(group, letter, new Vector2((float)left, baseline), scale * (float)unit, color);
            pen += font.Advance(letter) * unit;
        }
        for (int index = 0; index < group.Length; index++)
        {
            if (group[index] == Vector4.Zero) continue;
            Vector4 source = group[index] * (opacity * Coverage(clip, index % width, index / width));
            if (additive) source.W = 0;
            Pixels[index] = source + Pixels[index] * (1 - source.W);
        }
    }

    void Letter(Vector4[] group, int letter, Vector2 pen, Vector2 unit, Vector4 color)
    {
        var lines = font.Lines(letter);
        if (lines.Count == 0) return;
        Vector2 down = unit * new Vector2(1, -1);
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        for (int index = 0; index < lines.Count; index++)
        {
            var line = (From: pen + lines[index].From * down, To: pen + lines[index].To * down);
            lines[index] = line;
            low = Vector2.Min(low, line.From);
            high = Vector2.Max(high, line.From);
        }
        int left = Math.Clamp((int)MathF.Floor(low.X), 0, width);
        int right = Math.Clamp((int)MathF.Ceiling(high.X), 0, width);
        int bottom = Math.Clamp((int)MathF.Ceiling(high.Y), 0, height);
        if (left >= right) return;
        var turns = new int[(right - left) * Samples + 1];
        var inside = new int[right - left];
        for (int y = Math.Clamp((int)MathF.Floor(low.Y), 0, height); y < bottom; y++)
        {
            Array.Clear(inside);
            for (int row = 0; row < Samples; row++)
            {
                float sampleY = y + (row + 0.5f) / Samples;
                Array.Clear(turns);
                foreach (var (from, to) in lines)
                {
                    if (from.Y <= sampleY == to.Y <= sampleY) continue;
                    float x = from.X + (sampleY - from.Y) * (to.X - from.X) / (to.Y - from.Y);
                    int first = Math.Clamp((int)MathF.Ceiling((x - left) * Samples - 0.5f), 0, turns.Length - 1);
                    turns[first] += to.Y > from.Y ? 1 : -1;
                }
                int winding = 0;
                for (int sample = 0; sample < turns.Length - 1; sample++)
                {
                    winding += turns[sample];
                    if (winding != 0) inside[sample / Samples]++;
                }
            }
            for (int x = left; x < right; x++)
            {
                float alpha = color.W * inside[x - left] / (Samples * Samples);
                ref Vector4 pixel = ref group[y * width + x];
                pixel = new Vector4(color.X * alpha, color.Y * alpha, color.Z * alpha, alpha) + pixel * (1 - alpha);
            }
        }
    }

    static float Coverage(Func<Vector2, bool>? clip, int x, int y)
    {
        if (clip == null) return 1;
        int inside = 0;
        for (int sample = 0; sample < Samples * Samples; sample++)
            if (clip(new Vector2(x + (sample % Samples + 0.5f) / Samples, y + (sample / Samples + 0.5f) / Samples)))
                inside++;
        return inside / (float)(Samples * Samples);
    }
}
