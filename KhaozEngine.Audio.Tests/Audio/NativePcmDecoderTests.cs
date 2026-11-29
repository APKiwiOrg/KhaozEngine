using System;
using System.Buffers.Binary;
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
    [InlineData("stereo.mp3", 2, 44100, 13824, 2, "VBRI")]
    [InlineData("stereo.mp3", 2, 44100, 13824, 2, "ID3v2.4 footer")]
    public void BoundedReadsMatchManagedPcm(string asset, int channels, int rate, int frames, int tolerance,
        string metadata = "")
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
            string fixture = Path.Combine(AppContext.BaseDirectory, "AudioFixtures", asset);
            switch (metadata)
            {
                case "VBRI":
                    File.WriteAllBytes(path, ReplaceInfoWithVbri(File.ReadAllBytes(fixture), frames));
                    break;
                case "ID3v2.4 footer":
                    File.Copy(fixture, path);
                    using (var appended = File.Open(path, FileMode.Append))
                    {
                        appended.Write("ID3"u8);
                        appended.Write([4, 0, 0x10, 0, 0, 0, 12]);
                        appended.Write("TIT2"u8);
                        appended.Write([0, 0, 0, 2, 0, 0, 0, (byte)'x']);
                        appended.Write("3DI"u8);
                        appended.Write([4, 0, 0x10, 0, 0, 0, 12]);
                    }
                    break;
                default:
                    File.Copy(fixture, path);
                    break;
            }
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

        output.WriteLine($"{asset} {metadata} {rate} Hz, {channels} channels, {frames} frames, maximum PCM16 delta {maxDifference}");
        Assert.InRange(maxDifference, 0, tolerance);
    }

    [NativeTheory]
    [InlineData("VBRI")]
    [InlineData("ID3v2.4")]
    public void Mp3AncillaryMarkersPreserveEverySample(string marker)
    {
        using var scratch = new AudioTestFiles();
        string clean = Path.Combine(AppContext.BaseDirectory, "AudioFixtures", "silence-tone-silence.mp3");
        byte[] marked = File.ReadAllBytes(clean);
        if (marker == "VBRI")
        {
            Span<byte> ancillary = marked.AsSpan(36, 26);
            ancillary.Clear();
            "VBRI"u8.CopyTo(ancillary);
        }
        else
        {
            ReadOnlySpan<byte> tag = "ID3\x04\0\x10\0\0\0\x0fTIT2\0\0\0\x05\0\0\x03Tone3DI\x04\0\x10\0\0\0\x0f"u8;
            tag.CopyTo(marked.AsSpan(marked.Length - tag.Length));
        }

        string changed = scratch.PathFor("ancillary.mp3");
        File.WriteAllBytes(changed, marked);
        using var control = NativePcmDecoder.Open(clean);
        using var actual = NativePcmDecoder.Open(changed);
        const int samples = 16128 * 2;
        short[] expected = ReadAll(control, 193 * 2, samples);
        Assert.Equal(samples, expected.Length);
        Assert.Equal(expected, ReadAll(actual, 193 * 2, samples));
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

    private static byte[] ReplaceInfoWithVbri(byte[] mp3, int pcmFrames)
    {
        int offset = mp3.AsSpan().IndexOf("Info"u8);
        Assert.True(offset >= 0);
        Span<byte> vbri = mp3.AsSpan(offset, 28);
        vbri.Clear();
        "VBRI"u8.CopyTo(vbri);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[4..], 1);
        int mpegBytes = mp3.Length - (offset - 36);
        BinaryPrimitives.WriteInt32BigEndian(vbri[10..], mpegBytes);
        int audioFrames = pcmFrames / 1152;
        BinaryPrimitives.WriteInt32BigEndian(vbri[14..], audioFrames);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[18..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[20..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[22..], 2);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[24..], (ushort)audioFrames);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[26..], (ushort)mpegBytes);
        return mp3;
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
