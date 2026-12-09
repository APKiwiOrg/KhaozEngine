using System;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu;

internal readonly record struct PairedPixelComparison(int MaxChannelDifference, int PixelsAboveOne,
    int PixelsAboveBar, (int X, int Y)? WorstPixel, bool Passed)
{
    const int ChannelLimit = 2;
    const int PixelsPerAllowedAboveOne = 1000;

    internal static void RequireMatchingPackets(ulong managedDigest, ulong nativeDigest)
        => Assert.Equal(managedDigest, nativeDigest);

    internal static PairedPixelComparison Compare(ulong managedDigest, ulong nativeDigest,
        ReadOnlySpan<byte> managed, ReadOnlySpan<byte> native, int width, int height)
    {
        RequireMatchingPackets(managedDigest, nativeDigest);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        int length = checked(width * height * 4);
        if (managed.Length != length) throw new ArgumentException("Expected width x height RGBA8 pixels.", nameof(managed));
        if (native.Length != length) throw new ArgumentException("Expected width x height RGBA8 pixels.", nameof(native));

        int worst = 0, aboveOne = 0, aboveBar = 0;
        (int X, int Y)? worstPixel = null;
        for (int offset = 0; offset < length; offset += 4)
        {
            int delta = PixelDifference(managed, native, offset);
            if (delta > 1) aboveOne++;
            if (delta > ChannelLimit) aboveBar++;
            if (delta <= worst) continue;

            worst = delta;
            int pixel = offset / 4;
            worstPixel = (pixel % width, pixel / width);
        }

        bool passed = aboveBar == 0 && aboveOne <= (length / 4) / PixelsPerAllowedAboveOne;
        return new(worst, aboveOne, aboveBar, worstPixel, passed);
    }

    internal static PairedPixelComparison AssertWithinBar(ulong managedDigest, ulong comparisonDigest, byte[] managed, byte[] comparison,
        int width, int height, string name, string backend, string evidenceDir, ITestOutputHelper output,
        string comparisonLabel = "native")
    {
        var result = Compare(managedDigest, comparisonDigest, managed, comparison, width, height);
        string statistics = $"{name} on {backend}. Maximum channel difference {result.MaxChannelDifference}/255. " +
            $"{result.PixelsAboveOne}/{width * height} pixels above 1/255, " +
            $"{result.PixelsAboveBar} above {ChannelLimit}/255. Worst pixel {result.WorstPixel?.ToString() ?? "none"}. " +
            $"Packet digest {managedDigest:X16}.";
        output.WriteLine(statistics);
        if (result.Passed) return result;

        byte[] difference = new byte[managed.Length];
        for (int offset = 0; offset < difference.Length; offset += 4)
        {
            byte delta = (byte)PixelDifference(managed, comparison, offset);
            difference[offset] = difference[offset + 1] = difference[offset + 2] = delta;
            difference[offset + 3] = byte.MaxValue;
        }

        string managedPath = GoldenCompare.WriteEvidence(evidenceDir, name, backend, "paired-managed", managed, width, height);
        string comparisonPath = GoldenCompare.WriteEvidence(evidenceDir, name, backend, $"paired-{comparisonLabel}",
            comparison, width, height);
        string diffPath = GoldenCompare.WriteEvidence(evidenceDir, name, backend, "paired-diff", difference, width, height);
        Assert.True(result.Passed, $"{statistics}\nEvidence: {managedPath}\n{comparisonPath}\n{diffPath}");
        return result;
    }

    static int PixelDifference(ReadOnlySpan<byte> managed, ReadOnlySpan<byte> native, int offset)
    {
        int maximum = 0;
        for (int channel = 0; channel < 4; channel++)
            maximum = Math.Max(maximum, Math.Abs(managed[offset + channel] - native[offset + channel]));
        return maximum;
    }
}
