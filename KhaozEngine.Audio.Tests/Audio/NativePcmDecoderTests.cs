using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using KhaozEngine.Audio.Decoding;
using KhaozEngine.Tests.Native;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests;

public sealed class NativePcmDecoderTests(ITestOutputHelper output)
{
    private const int WindowsSharingViolation = unchecked((int)0x80070020);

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

    [NativeFact]
    public void DisposingAnActiveMp3DecoderReleasesTheSource()
    {
        using var scratch = new AudioTestFiles();
        string path = scratch.PathFor("stereo.mp3");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "AudioFixtures", "stereo.mp3"), path);

        using (var decoder = NativePcmDecoder.Open(path))
        {
            var frame = new short[decoder.Channels];
            Assert.Equal(frame.Length, decoder.ReadSamples(frame, 0, frame.Length));
            if (OperatingSystem.IsWindows())
            {
                var refused = Assert.Throws<IOException>(() =>
                {
                    using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                });
                Assert.Equal(WindowsSharingViolation, refused.HResult);
            }
        }

        using var reopened = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
    }

    [NativeTheory]
    [InlineData("version-zero VBRI", 44100, 16128)]
    [InlineData("short VBRI seek coverage", 44100, 16128)]
    [InlineData("single frame with lookalikes", 44100, 1152)]
    [InlineData("appended tag after lookalikes", 48000, 12672)]
    [InlineData("midstream padding", 44100, 16128)]
    [InlineData("leading junk with short sync run", 44100, 16128)]
    [InlineData("anchored free format", 44100, 3456)]
    public void Mp3FramingPreservesPhysicalPcm(string scenario, int rate, int frames)
    {
        using var scratch = new AudioTestFiles();
        string cleanPath = scratch.PathFor("clean.mp3");
        string variantPath = scratch.PathFor("framed.mp3");
        byte[] clean = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "AudioFixtures", "silence-tone-silence.mp3"));
        ReadOnlySpan<byte> tag = "ID3\x04\0\x10\0\0\0\x0fTIT2\0\0\0\x05\0\0\x03Tone3DI\x04\0\x10\0\0\0\x0f"u8;
        ReadOnlySpan<byte> lookalike = [0xff, 0xf3, 0x14, 0xc0];
        byte[] variant;
        int skippedSamples = 0;
        switch (scenario)
        {
            case "version-zero VBRI":
                variant = (byte[])clean.Clone();
                Span<byte> marker = variant.AsSpan(36, 26);
                marker.Clear();
                "VBRI"u8.CopyTo(marker);
                break;
            case "short VBRI seek coverage":
                variant = (byte[])clean.Clone();
                WriteVbri(variant.AsSpan(36, 28), clean.Length, 13, 12, (ushort)(clean.Length - 208));
                skippedSamples = 1152 * 2;
                break;
            case "single frame with lookalikes":
                clean = clean[..208];
                variant = (byte[])clean.Clone();
                lookalike.CopyTo(variant.AsSpan(125));
                lookalike.CopyTo(variant.AsSpan(149));
                tag.CopyTo(variant.AsSpan(173));
                break;
            case "appended tag after lookalikes":
                clean = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "AudioFixtures", "mp3-framing-48k.mp3"));
                variant = [.. clean, .. tag];
                int windowStart = clean.Length - 8192;
                for (int frame = 0; frame < 11; frame++)
                    lookalike.CopyTo(variant.AsSpan(windowStart + frame * 24));
                break;
            case "midstream padding":
                int boundary = 0;
                for (int frame = 0; frame < 5; frame++)
                    boundary = NextFramingFixtureFrame(clean, boundary);
                variant = [.. clean.AsSpan(0, boundary), 0, 0, 0, 0, 0, .. clean.AsSpan(boundary)];
                break;
            case "leading junk with short sync run":
                var prefix = new byte[76];
                for (int frame = 0; frame < 3; frame++)
                    lookalike.CopyTo(prefix.AsSpan(1 + frame * 24));
                variant = [.. prefix, .. clean];
                break;
            case "anchored free format":
                variant = (byte[])clean.Clone();
                int last = 0;
                for (int frame = 0; frame < 3; frame++)
                {
                    variant[last + 2] &= 0x0f;
                    last = NextFramingFixtureFrame(clean, last);
                }
                clean = clean[..last];
                variant = variant[..last];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        File.WriteAllBytes(cleanPath, clean);
        File.WriteAllBytes(variantPath, variant);
        using var control = NativePcmDecoder.Open(cleanPath);
        using var actual = NativePcmDecoder.Open(variantPath);
        Assert.Equal(2, actual.Channels);
        Assert.Equal(rate, actual.SampleRate);
        short[] expected = ReadAll(control, 193 * 2, frames * 2);
        Assert.Equal(frames * 2, expected.Length);
        Assert.Equal(expected[skippedSamples..], ReadAll(actual, 193 * 2, expected.Length - skippedSamples));
    }

    [NativeTheory]
    [InlineData("short third free-format frame", 2)]
    [InlineData("new free-format size after gap", 9)]
    [InlineData("zero VBRI counts after Xing", 3)]
    public void Mp3ReadsEachCompleteFrame(string scenario, int completeFrames)
    {
        using var scratch = new AudioTestFiles();
        string path = scratch.PathFor("frames.mp3");
        using (var stream = File.Create(path))
        {
            void WriteSilentFrames(int count, int length, byte bitrate = 0)
            {
                var frame = new byte[length];
                frame[0] = 0xff;
                frame[1] = 0xfb;
                frame[2] = bitrate;
                frame[3] = 0xc0;
                for (int i = 0; i < count; ++i)
                    stream.Write(frame);
            }

            switch (scenario)
            {
                case "short third free-format frame":
                    WriteSilentFrames(2, 208);
                    WriteSilentFrames(1, 4);
                    break;
                case "new free-format size after gap":
                    WriteSilentFrames(5, 208);
                    stream.WriteByte(0);
                    WriteSilentFrames(4, 313);
                    break;
                case "zero VBRI counts after Xing":
                    WriteSilentFrames(3, 208, 0x50);
                    stream.Position = 21;
                    stream.Write("Xing\0\0\0\u0001\0\0\0\u0002"u8);
                    stream.Position = 36;
                    stream.Write("VBRI\0\u0001"u8);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(scenario));
            }
        }

        using var decoder = NativePcmDecoder.Open(path);
        Assert.Equal(1, decoder.Channels);
        var samples = new short[1152];
        for (int i = 0; i < completeFrames; ++i)
            Assert.Equal(samples.Length, decoder.ReadSamples(samples, 0, samples.Length));
        if (scenario == "short third free-format frame")
            Assert.Throws<InvalidDataException>(() => decoder.ReadSamples(samples, 0, samples.Length));
        else
            Assert.Equal(0, decoder.ReadSamples(samples, 0, samples.Length));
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

    private static int NextFramingFixtureFrame(byte[] mp3, int offset) => offset + 208 + ((mp3[offset + 2] >> 1) & 1);

    private static byte[] ReplaceInfoWithVbri(byte[] mp3, int pcmFrames)
    {
        int offset = mp3.AsSpan().IndexOf("Info"u8);
        Assert.True(offset >= 0);
        int mpegBytes = mp3.Length - (offset - 36);
        int audioFrames = pcmFrames / 1152;
        WriteVbri(mp3.AsSpan(offset, 28), mpegBytes, audioFrames, (ushort)audioFrames, (ushort)mpegBytes);
        return mp3;
    }

    private static void WriteVbri(Span<byte> vbri, int streamBytes, int frames, ushort indexedFrames, ushort indexedBytes)
    {
        vbri.Clear();
        "VBRI"u8.CopyTo(vbri);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[4..], 1);
        BinaryPrimitives.WriteInt32BigEndian(vbri[10..], streamBytes);
        BinaryPrimitives.WriteInt32BigEndian(vbri[14..], frames);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[18..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[20..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[22..], 2);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[24..], indexedFrames);
        BinaryPrimitives.WriteUInt16BigEndian(vbri[26..], indexedBytes);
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

    internal sealed class AudioTestFiles(string prefix = "音録-") : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("khaoz-audio-").FullName;

        public string PathFor(string asset) => Path.Combine(_directory, prefix + asset);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException exception) when (OperatingSystem.IsWindows() &&
                                                exception.HResult == WindowsSharingViolation)
            {
                Trace.TraceWarning($"A Windows sharing lock prevented removing the audio fixture '{_directory}'.");
            }
        }
    }
}
