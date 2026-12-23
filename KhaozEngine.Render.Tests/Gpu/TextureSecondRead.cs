using System;

namespace KhaozEngine.Tests.Gpu;

internal static class TextureSecondRead
{
    /// <summary>Tells a lost read from a lost store: what a repeated read gives, and how much of the first was empty or wrong.</summary>
    internal static string Describe(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, ReadOnlySpan<byte> expected,
        int texelBytes, Range compared)
    {
        int texels = first.Length / texelBytes, zero = 0, wrong = 0, wrongAgain = 0;
        for (int i = 0; i < texels; i++)
        {
            ReadOnlySpan<byte> texel = first.Slice(i * texelBytes, texelBytes);
            ReadOnlySpan<byte> want = expected.Slice(i * texelBytes, texelBytes)[compared];
            if (!texel.ContainsAnyExcept((byte)0)) zero++;
            if (!texel[compared].SequenceEqual(want)) wrong++;
            if (!second.Slice(i * texelBytes, texelBytes)[compared].SequenceEqual(want)) wrongAgain++;
        }
        return $"first read: {zero} zero and {wrong} differing of {texels} texels, second read: "
            + (wrongAgain == 0 ? "matches" : $"{wrongAgain} differing");
    }
}
