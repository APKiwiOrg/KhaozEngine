using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using KhaozEngine.Game;
using KhaozEngine.Render2D;
using KhaozEngine.Tests.Native;
using static KhaozEngine.Tests.Native.ImageCodecTestProcess;
using Xunit;

namespace KhaozEngine.Tests.Render2D;

internal static class ImageDecodeProcess
{
    internal static Task<string> Run(string? provider, string scenario, string? format = null) =>
        ImageCodecTestProcess.Run(typeof(ImageDecodeProcess).Assembly, provider, scenario == "stale-abi",
            format is null ? [scenario] : [scenario, format]);

    public static int Main(string[] args)
    {
        string? provider = Environment.GetEnvironmentVariable(CodecVariable);
        switch (args[0])
        {
            case "window-platform": return KhaozEngine.Tests.Windowing.PlatformReplayProcess.MainScenario(args[1]);
            case "stale-abi": VerifyStaleAbi(provider); break;
            case "startup-icon": VerifyStartupIcon(); break;
            case "header-refusal": VerifyHeaderRefusal(); break;
            case "flat-hdr-refusal": VerifyManagedFlatHdrRefusal(args[1]); break;
            case "bounded-refusal": VerifyBudgetRefusal(VisualImageFixtures.Encode(args[1])); break;
            case "measure": Measure(args[1], args.Length > 2 && args[2] == "bounded"); break;
            default: PrintRaster(provider, args[1], args[0] == "bounded"); break;
        }

        return 0;
    }

    private static void PrintRaster(string? provider, string format, bool bounded)
    {
        byte[] encoded = VisualImageFixtures.Encode(format, bounded);
        ImageRgba image = bounded ? VerifyDeclaredAllowance(encoded) : ImageRgba.Decode(encoded);
        Assert.Equal(provider != "managed", RuntimeImageCodec.IsNative);
        Console.WriteLine($"{image.Width}x{image.Height}:{Convert.ToBase64String(image.Pixels)}");
    }

    private static ImageRgba DecodeAtDeclaredAllowance(byte[] encoded)
    {
        var header = ImageDecodeAdmission.ReadHeader(encoded);
        return ImageRgba.DecodeBounded(encoded, header.PeakBytes - header.WorkspaceBytes,
            checked(header.Info.Width * header.Info.Height));
    }

    private static ImageRgba VerifyDeclaredAllowance(byte[] encoded)
    {
        var header = ImageDecodeAdmission.ReadHeader(encoded);
        var info = header.Info;
        long peak = header.PeakBytes;
        long allowance = peak - header.WorkspaceBytes;
        int pixels = checked(info.Width * info.Height);
        int before = ImageDecodeAdmission.PixelDecodeEntries;
        var refusal = Assert.Throws<ImageDecodeRefusal>(() => ImageRgba.DecodeBounded(encoded, allowance - 1, pixels));
        Assert.Equal(ImageDecodeStatus.CapacityExceeded, refusal.Status);
        Assert.Null(refusal.RequiredPeakBytes);
        Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);

        ImageRgba image = ImageRgba.DecodeBounded(encoded, allowance, pixels);
        if (RuntimeImageCodec.IsNative)
        {
            var replay = new byte[image.Pixels.Length];
            var measured = NativeVisualImageCodec.DecodeInto(encoded, replay, info.Width, info.Height, peak, pixels);
            Assert.InRange(measured.CombinedBytes, (ulong)replay.Length, (ulong)peak);
            Assert.Equal(image.Pixels, replay);
        }
        return image;
    }

    private static void VerifyStartupIcon()
    {
        byte[] encoded = VisualImageFixtures.Encode("png");
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, encoded);
            var icon = Assert.Single(GameApp.ResolveWindowIcons(new GameAppOptions { WindowIconPath = path }));
            Environment.SetEnvironmentVariable(CodecVariable, "managed");
            ImageRgba worker = Task.Run(() =>
            {
                ImageRgba decoded = ImageRgba.Decode(encoded);
                Assert.True(RuntimeImageCodec.IsNative);
                return decoded;
            }).GetAwaiter().GetResult();
            Assert.Equal((icon.Width, icon.Height), (worker.Width, worker.Height));
            Assert.Equal(icon.Pixels, worker.Pixels);
            Assert.False(worker.IsOpaqueAt(2, 1));
            Assert.True(worker.IsOpaqueAt(0, 1, 128));
            Console.WriteLine(Convert.ToBase64String(worker.Pixels));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void VerifyStaleAbi(string? provider)
    {
        byte[] encoded = VisualImageFixtures.Encode("png");
        if (provider == "managed")
        {
            Assert.Equal(VisualImageFixtures.Sample(), ImageRgba.Decode(encoded).Pixels);
            Assert.False(RuntimeImageCodec.IsNative);
            return;
        }

        var unbounded = Assert.Throws<ImageDecodeException>(() => ImageRgba.Decode(encoded));
        Assert.Equal(ImageDecodeStatus.BackendUnavailable, unbounded.Status);
        var failure = Assert.IsType<NativeImageBackendFailure>(unbounded.BackendFailure);
        Assert.Equal(NativeImageBackendStatus.AbiMismatch, failure.Status);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, failure.RuntimeIdentifier);
        Assert.Equal(4u, failure.ActualAbi);
        Assert.NotEqual(failure.ExpectedAbi, failure.ActualAbi);

        Environment.SetEnvironmentVariable(CodecVariable, "managed");
        var bounded = Task.Run(() => Assert.Throws<ImageDecodeRefusal>(() =>
            DecodeAtDeclaredAllowance(encoded))).GetAwaiter().GetResult();
        Assert.Equal(ImageDecodeStatus.BackendUnavailable, bounded.Status);
        Assert.Equal(failure, bounded.BackendFailure);
    }

    private static void VerifyHeaderRefusal()
    {
        byte[] gif = VisualImageFixtures.Encode("gif");
        int before = ImageDecodeAdmission.PixelDecodeEntries;
        var refusal = Assert.Throws<ImageDecodeRefusal>(() => ImageRgba.DecodeBounded(gif, long.MaxValue, int.MaxValue));
        Assert.Equal(ImageDecodeStatus.Unsupported, refusal.Status);
        Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);
        ImageRgba supported = ImageRgba.Decode(gif);
        Assert.Equal((VisualImageFixtures.Width, VisualImageFixtures.Height), (supported.Width, supported.Height));
    }

    private static void VerifyBudgetRefusal(byte[] encoded)
    {
        using var demand = new CapacityDemandProbe();
        var refusal = Assert.Throws<ImageDecodeRefusal>(() => DecodeAtDeclaredAllowance(encoded));
        Assert.Equal(ImageDecodeStatus.CapacityExceeded, refusal.Status);
        ulong required = Assert.IsType<ulong>(refusal.RequiredPeakBytes);
        var row = Assert.Single(demand.For("MaxPeakBytes"), e => CapacityDemandProbe.Read<bool>(e, "Refused"));
        Assert.Equal("ImageRgba.MaxPeakBytes.1", CapacityDemandProbe.Read<string>(row, "Site"));
        Assert.Equal((decimal)required, CapacityDemandProbe.Read<decimal>(row, "Requested"));
        Assert.Equal(VisualImageFixtures.Sample(), ImageRgba.Decode(encoded).Pixels);
    }

    private static void VerifyManagedFlatHdrRefusal(string format)
    {
        ImageRgba rle = ImageRgba.Decode(VisualImageFixtures.Encode("hdr"));
        Assert.Equal(8, rle.Width);
        Assert.Equal(2, rle.Height);
        Assert.Equal(255, rle.AlphaAt(0, 1));
        var refusal = Assert.Throws<ImageDecodeException>(() => ImageRgba.Decode(VisualImageFixtures.Encode(format)));
        Assert.Equal(ImageDecodeStatus.Unsupported, refusal.Status);
    }

    private static void Measure(string format, bool bounded)
    {
        byte[] encoded = VisualImageFixtures.Encode(format, bounded);
        var info = NativeVisualImageCodec.Probe(encoded);
        byte[] rgba = new byte[info.RgbaBytes];
        var peak = NativeVisualImageCodec.DecodeInto(encoded, rgba, info.Width, info.Height);
        long allowance = ImageDecodeAdmission.ReadHeader(encoded).PeakBytes;
        Console.WriteLine($"{info.Width}x{info.Height} {encoded.Length} {peak.NativeBytes} {peak.CombinedBytes} " +
            $"{allowance} {Convert.ToHexString(SHA256.HashData(encoded))} {Convert.ToHexString(SHA256.HashData(rgba))}");
    }
}
