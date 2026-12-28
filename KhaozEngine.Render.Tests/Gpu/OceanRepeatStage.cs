using System;
using System.IO;
using KhaozEngine.Imaging;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

internal enum OceanScalar { Byte = 1, Half = 2, Single = 4 }

internal sealed record OceanRepeatStage(string Name, int Width, int Height, int Channels, OceanScalar Scalar, byte[] Bytes)
{
    internal readonly record struct Difference(int Texels, double Maximum, int X, int Y, int Channel,
        string BeforeBits, string AfterBits)
    {
        public override string ToString() => Texels == 0 ? "equal"
            : FormattableString.Invariant($"{Texels} texels, max {Maximum:R} at ({X},{Y}) lane {Channel}, {BeforeBits} -> {AfterBits}");
    }

    internal Difference Compare(OceanRepeatStage current)
    {
        Assert.Equal((Name, Width, Height, Channels, Scalar),
            (current.Name, current.Width, current.Height, current.Channels, current.Scalar));
        int scalarBytes = (int)Scalar;
        int texelBytes = Channels * scalarBytes;
        Assert.Equal(Width * Height * texelBytes, Bytes.Length);
        Assert.Equal(Bytes.Length, current.Bytes.Length);
        Assert.NotEmpty(Bytes);
        if (Bytes.AsSpan().SequenceEqual(current.Bytes)) return default;

        int count = 0, worst = -1, worstLane = 0;
        double maximum = 0;
        for (int offset = 0; offset < Bytes.Length; offset += texelBytes)
        {
            var before = Bytes.AsSpan(offset, texelBytes);
            var after = current.Bytes.AsSpan(offset, texelBytes);
            if (before.SequenceEqual(after)) continue;

            count++;
            for (int channel = 0; channel < Channels; channel++)
            {
                var oldBits = before.Slice(channel * scalarBytes, scalarBytes);
                var newBits = after.Slice(channel * scalarBytes, scalarBytes);
                if (oldBits.SequenceEqual(newBits)) continue;
                double delta = Delta(oldBits, newBits);
                if (worst >= 0 && delta <= maximum) continue;
                maximum = delta;
                worst = offset;
                worstLane = channel;
            }
        }
        int texel = worst / texelBytes;
        int lane = worst + worstLane * scalarBytes;
        return new(count, maximum, texel % Width, texel / Width, worstLane,
            Convert.ToHexString(Bytes.AsSpan(lane, scalarBytes)),
            Convert.ToHexString(current.Bytes.AsSpan(lane, scalarBytes)));
    }

    internal void Write(string folder) => File.WriteAllBytes(Path.Combine(folder, Name + ".bin"), Bytes);

    internal OceanRepeatStage Load(string folder) =>
        this with { Bytes = File.ReadAllBytes(Path.Combine(folder, Name + ".bin")) };

    internal void WriteDifference(string folder, OceanRepeatStage current, Difference difference)
    {
        if (Height == 1 || difference.Texels == 0) return;
        int width = Math.Min(33, Width), height = Math.Min(33, Height);
        int left = Math.Clamp(difference.X - width / 2, 0, Width - width);
        int top = Math.Clamp(difference.Y - height / 2, 0, Height - height);
        int scalarBytes = (int)Scalar;
        var crop = new byte[width * height * 4];
        var oldCrop = new byte[crop.Length];
        var newCrop = new byte[crop.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int texel = (top + y) * Width + left + x;
                int output = (y * width + x) * 4;
                double pixelDelta = 0;
                bool changed = false;
                for (int channel = 0; channel < Channels; channel++)
                {
                    int offset = (texel * Channels + channel) * scalarBytes;
                    var before = Bytes.AsSpan(offset, scalarBytes);
                    var after = current.Bytes.AsSpan(offset, scalarBytes);
                    if (Scalar == OceanScalar.Byte)
                    {
                        oldCrop[output + channel] = before[0];
                        newCrop[output + channel] = after[0];
                    }
                    if (before.SequenceEqual(after)) continue;
                    changed = true;
                    pixelDelta = Math.Max(pixelDelta, Delta(before, after));
                }
                byte shade = changed ? (byte)(double.IsInfinity(pixelDelta) ? 255
                    : difference.Maximum > 0 && double.IsFinite(difference.Maximum)
                        ? 32 + (int)(223 * pixelDelta / difference.Maximum) : 32) : (byte)0;
                crop[output] = crop[output + 1] = crop[output + 2] = shade;
                crop[output + 3] = byte.MaxValue;
            }
        }
        PngWriter.Save(Path.Combine(folder, Name + "-diff.png"), crop, width, height);
        if (Scalar != OceanScalar.Byte) return;
        PngWriter.Save(Path.Combine(folder, Name + "-before.png"), oldCrop, width, height);
        PngWriter.Save(Path.Combine(folder, Name + "-after.png"), newCrop, width, height);
    }

    double Delta(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after)
    {
        double delta = Math.Abs(Value(before) - Value(after));
        return double.IsNaN(delta) ? double.PositiveInfinity : delta;
    }

    double Value(ReadOnlySpan<byte> bytes) => Scalar switch
    {
        OceanScalar.Byte => bytes[0],
        OceanScalar.Half => (double)BitConverter.ToHalf(bytes),
        _ => BitConverter.ToSingle(bytes),
    };
}
