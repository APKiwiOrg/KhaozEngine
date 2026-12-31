using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KhaozEngine.Tests.Render3D;

/// <summary>
/// Expected pixels of text: each outline, 16 by 16 samples a pixel, on the nearest quarter pixel across and with the
/// baseline on a whole one. Small letters and capitals end on whole pixels. Thicker letters hold every
/// sample that is near enough to the outline, and so does the band around a letter, which has round corners here.
/// </summary>
internal sealed class CanvasTextReference(FontOutlines font, int width, int height)
{
    const int Samples = 16;
    // So little below halfway still goes on to the next place.
    const double Tie = 1.0 / 256;
    const float MostFittedRows = 32;
    // Up to this size the heights are those of browsers.
    const float BrowserSize = 18.001f;

    internal Vector4[] Pixels { get; } = new Vector4[width * height];

    internal void Text(string text, Vector2 place, float size, Vector4 color, Vector2 scale, Vector2 move,
        float opacity = 1, bool additive = false, Func<Vector2, bool>? clip = null, float thicken = 0,
        float outline = 0, float soft = 0)
    {
        var group = new Vector4[width * height];
        double unit = size / (double)font.Em;
        double pen = 0;
        int baseline = (int)Math.Floor((place.Y + font.Ascent * unit) * scale.Y + move.Y + Tie + 0.5);
        foreach (char character in text)
        {
            int letter = font.Letter(character);
            double left = Math.Floor(((place.X + pen) * scale.X + move.X + Tie) * 4 + 0.5) / 4;
            float[] ink = new float[width * height];
            Letter(ink, letter, new Vector2((float)left, baseline), scale * (float)unit, scale * thicken / 2, scale * outline);
            if (soft != 0) ink = Blurred(Blurred(ink, soft / 2 * scale.X, 1), soft / 2 * scale.Y, width);
            for (int index = 0; index < group.Length; index++)
            {
                float alpha = color.W * ink[index];
                group[index] = new Vector4(color.X * alpha, color.Y * alpha, color.Z * alpha, alpha) + group[index] * (1 - alpha);
            }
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

    // A bell curve in one direction, whose neighbours are this many pixels away.
    static float[] Blurred(float[] ink, float deviation, int step)
    {
        int far = (int)MathF.Ceiling(4 * deviation);
        float[] weights = [.. Enumerable.Range(-far, 2 * far + 1).Select(away => MathF.Exp(-away * away / (2 * deviation * deviation)))];
        float sum = weights.Sum();
        var result = new float[ink.Length];
        for (int index = 0; index < ink.Length; index++)
        for (int away = -far; ink[index] != 0 && away <= far; away++)
            if (index + away * step is int near && near >= 0 && near < ink.Length)
                result[near] += ink[index] * weights[away + far] / sum;
        return result;
    }

    void Letter(float[] ink, int letter, Vector2 pen, Vector2 unit, Vector2 thicker, Vector2 outline)
    {
        var lines = font.Lines(letter);
        if (lines.Count == 0) return;
        Func<float, float> rows = Rows(lines, unit.Y, thicker.Y);
        Vector2 growth = thicker + outline;
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        for (int index = 0; index < lines.Count; index++)
        {
            var line = (From: Pixel(lines[index].From), To: Pixel(lines[index].To));
            lines[index] = line;
            low = Vector2.Min(low, line.From);
            high = Vector2.Max(high, line.From);
        }
        low -= growth;
        high += growth;
        int left = Math.Clamp((int)MathF.Floor(low.X), 0, width);
        int right = Math.Clamp((int)MathF.Ceiling(high.X), 0, width);
        int bottom = Math.Clamp((int)MathF.Ceiling(high.Y), 0, height);
        if (left >= right) return;

        Vector2 Pixel(Vector2 point) => pen + new Vector2(point.X * unit.X, -rows(point.Y));

        // The distance counts before the group stretches the letter.
        bool Near(Vector2 sample, List<(Vector2 From, Vector2 To)> close)
        {
            foreach (var (from, to) in close)
            {
                if (MathF.Min(from.X, to.X) - growth.X > sample.X || MathF.Max(from.X, to.X) + growth.X < sample.X) continue;
                Vector2 along = (to - from) / growth, offset = (sample - from) / growth;
                float part = Math.Clamp(Vector2.Dot(offset, along) / MathF.Max(along.LengthSquared(), 1e-12f), 0, 1);
                if ((offset - along * part).LengthSquared() <= 1) return true;
            }
            return false;
        }

        var turns = new int[(right - left) * Samples + 1];
        var inside = new int[right - left];
        for (int y = Math.Clamp((int)MathF.Floor(low.Y), 0, height); y < bottom; y++)
        {
            Array.Clear(inside);
            for (int row = 0; row < Samples; row++)
            {
                float sampleY = y + (row + 0.5f) / Samples;
                var close = lines.FindAll(line => growth != Vector2.Zero &&
                    MathF.Min(line.From.Y, line.To.Y) - growth.Y <= sampleY && MathF.Max(line.From.Y, line.To.Y) + growth.Y >= sampleY);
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
                    if (winding != 0 || Near(new Vector2(left + (sample + 0.5f) / Samples, sampleY), close)) inside[sample / Samples]++;
                }
            }
            for (int x = left; x < right; x++)
                ink[y * width + x] = inside[x - left] / (float)(Samples * Samples);
        }
    }

    // From font units to pixels. A letter follows the lines on which it ends, and is stretched evenly between them. One
    // that grows later stops short of them by as much.
    Func<float, float> Rows(List<(Vector2 From, Vector2 To)> letter, float unit, float growth)
    {
        float largest = MostFittedRows / Top('d');
        bool browser = unit * font.Em <= BrowserSize;
        float small = Top(browser ? 'o' : 'x');
        float reach = 1.5f * (Top('o') - Top('x'));
        var held = new List<float>();
        foreach (float line in (float[])[-Top('p', down: true), 0, small, Top('H'), Top('d')])
            if (line == 0 || EndsAt(line))
                held.Add(line);
        float[] rows = [.. held.Select(line => Row(line) + (!EndsAt(line) ? 0 : line > 0 ? -growth : growth))];
        return height =>
        {
            int above = held.FindIndex(line => line >= height);
            if (above == 0) return rows[0] + (height - held[0]) * unit;
            if (above < 0) return rows[^1] + (height - held[^1]) * unit;
            float part = (height - held[above - 1]) / (held[above] - held[above - 1]);
            return float.Lerp(rows[above - 1], rows[above], part);
        };

        bool EndsAt(float line) => Ends(letter).Any(end => MathF.Abs(end - line) <= reach);

        float Row(float line)
        {
            if (browser && line <= 0) return line * unit;
            if (browser) return line == small ? SmallRows() : CapitalRows() + (line - Top('H')) * unit;
            if (unit <= largest) return WholeRow(line, unit);
            // A larger letter has at least the rows of the largest one that is fitted.
            float held = WholeRow(line, largest);
            return line > 0 ? MathF.Max(held, line * unit) : MathF.Min(held, line * unit);
        }

        float WholeRow(float line, float scale)
        {
            float emPixels = scale * font.Em;
            float growthFraction = Math.Clamp((emPixels - 18) / 2, 0, 1);
            float pixels = line * scale;
            if (line > 0) pixels += growthFraction * 0.0106f * emPixels;
            float row = MathF.Floor(pixels + (line > 0 ? 0.625f : 0.5f));
            return AboveDots(line, row, line > small ? WholeRow(small, scale) : 0, scale);
        }

        // Two rows over the small letters are left for dots and accents.
        float AboveDots(float line, float row, float below, float scale) =>
            (line - Top('x')) * scale < 1.5f ? row : MathF.Max(row, below + 2);

        float Thick(float line) => (line + 0.0106f * font.Em) * unit;

        float SmallRows() => MathF.Floor(Thick(small) + 0.625f);

        float CapitalRows()
        {
            float stretched = Thick(Top('H')) * SmallRows() / Thick(small);
            float near = MathF.Floor(stretched + 0.5f);
            float row = MathF.Abs(stretched - near) <= 0.2f ? near : MathF.Floor(Thick(Top('H')) + 0.5f);
            return AboveDots(Top('H'), row, SmallRows(), unit);
        }
    }

    float Top(char character, bool down = false) =>
        font.Lines(font.Letter(character)).Max(line => down ? -line.From.Y : line.From.Y);

    // Where a contour turns between up and down, or runs flat.
    static IEnumerable<float> Ends(List<(Vector2 From, Vector2 To)> letter)
    {
        int start = 0;
        for (int index = 0; index < letter.Count; index++)
        {
            bool closes = index + 1 == letter.Count || letter[index + 1].From != letter[index].To;
            float before = letter[index].From.Y, here = letter[index].To.Y;
            float after = letter[closes ? start : index + 1].To.Y;
            if ((here >= before && here >= after) || (here <= before && here <= after)) yield return here;
            if (closes) start = index + 1;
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
