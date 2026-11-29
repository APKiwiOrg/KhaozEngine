using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Audio.Decoding;
using KhaozEngine.Tests.Native;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests;

public sealed class NativePcmDecoderTests(ITestOutputHelper output)
{
    [NativeTheory]
    [InlineData("mono.wav", 1, 22050, 4103, 0)]
    [InlineData("stereo.wav", 2, 22050, 4103, 0)]
    [InlineData("mono.ogg", 1, 44100, 12348, 2)]
    [InlineData("stereo.ogg", 2, 44100, 12348, 2)]
    [InlineData("mono.mp3", 1, 44100, 13824, 2)]
    [InlineData("stereo.mp3", 2, 44100, 13824, 2)]
    public void BoundedReadsMatchManagedPcm(string asset, int channels, int rate, int frames, int tolerance)
    {
        using var scratch = new AudioTestFiles();
        string path = scratch.PathFor(asset);
        if (asset.EndsWith(".wav", StringComparison.Ordinal))
        {
            var samples = new short[frames * channels];
            for (int i = 0; i < samples.Length; ++i)
                samples[i] = (short)((i * 31337) % 65536 - 32768);
            File.WriteAllBytes(path, WavDecoderTests.BuildWavWithLeadingChunk(
                "LIST", [1, 2, 3, 4, 5], (short)channels, rate, samples));
        }
        else
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "AudioFixtures", asset), path);
        }

        using var input = File.OpenRead(path);
        using IPcmDecoder managed = Path.GetExtension(path) switch
        {
            ".wav" => new WavDecoder(input),
            ".ogg" => new OggDecoder(input),
            _ => new Mp3Decoder(input)
        };
        using var native = NativePcmDecoder.Open(path);
        Assert.Equal(rate, managed.SampleRate);
        Assert.Equal(rate, native.SampleRate);
        Assert.Equal(channels, managed.Channels);
        Assert.Equal(channels, native.Channels);

        short[] expected = ReadAll(managed, 251 * channels, frames * channels);
        short[] actual = ReadAll(native, 193 * channels, frames * channels);
        Assert.Equal(frames * channels, expected.Length);
        Assert.Equal(expected.Length, actual.Length);
        int maxDifference = 0;
        for (int i = 0; i < expected.Length; ++i)
            maxDifference = Math.Max(maxDifference, Math.Abs(expected[i] - actual[i]));

        output.WriteLine($"{asset} {rate} Hz, {channels} channels, {frames} frames, maximum PCM16 delta {maxDifference}");
        Assert.InRange(maxDifference, 0, tolerance);
    }

    [NativeTheory]
    [InlineData(1)]
    [InlineData(5)]
    public void WavReadCanSplitAStereoFrame(int count)
    {
        using var scratch = new AudioTestFiles();
        string path = scratch.PathFor("split.wav");
        short[] samples = [111, -222, 333, -444, 555, -666];
        File.WriteAllBytes(path, WavDecoderTests.BuildWavWithLeadingChunk("LIST", [1], 2, 22050, samples));
        using var decoder = NativePcmDecoder.Open(path);
        Assert.Equal(samples, ReadAll(decoder, count, samples.Length));
    }

    private static short[] ReadAll(IPcmDecoder decoder, int count, int expectedSamples)
    {
        var samples = new List<short>();
        var buffer = new short[count + 2];
        while (samples.Count <= expectedSamples)
        {
            Array.Fill(buffer, short.MinValue);
            int read = decoder.ReadSamples(buffer, 1, count);
            Assert.InRange(read, 0, count);
            Assert.Equal(short.MinValue, buffer[0]);
            Assert.Equal(short.MinValue, buffer[read + 1]);
            if (read == 0)
                return samples.ToArray();
            samples.AddRange(buffer.AsSpan(1, read));
        }

        throw new InvalidOperationException("Decoded more samples than the fixture contains.");
    }

    private sealed class AudioTestFiles : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("khaoz-audio-").FullName;

        public string PathFor(string asset) => Path.Combine(_directory, "音録-" + asset);

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
