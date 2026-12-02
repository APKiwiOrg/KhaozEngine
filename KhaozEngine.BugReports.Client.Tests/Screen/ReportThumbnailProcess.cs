using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.BugReports;
using KhaozEngine.BugReports.Client;
using KhaozEngine.Imaging;
using KhaozEngine.Render2D;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.BugReports.Client.Screen;

internal static class ReportThumbnailProcess
{
    internal static Task<string> Run(string provider, string scenario, string? fixture = null) =>
        ImageCodecTestProcess.Run(typeof(ReportThumbnailProcess).Assembly, provider, scenario == "stale-abi",
            fixture is null ? [scenario] : [scenario, fixture]);

    public static int Main(string[] args)
    {
        switch (args[0])
        {
            case "pixels":
                PrintPixels(args[1]);
                break;
            case "refusal":
                VerifyRefusal(args[1]);
                break;
            case "stale-abi":
                VerifyStaleAbi();
                break;
            default:
                throw new ArgumentException("Unknown report thumbnail scenario.");
        }
        return 0;
    }

    internal static byte[] IncompleteScan(byte[] jpeg)
    {
        int scan = Marker(jpeg, 0xDA);
        int size = (jpeg[scan + 2] << 8) | jpeg[scan + 3];
        return jpeg[..(scan + 2 + size)];
    }

    private static void PrintPixels(string fixture)
    {
        ImageRgba thumbnail = fixture switch
        {
            "screenshot" => Screenshot(Encode(2560, 1441, quality: 92), 2560, 1441),
            "clip" => Clip(Encode(960, 540, quality: 70), 960, 540),
            "full-chroma-halves.jpg" => Clip(ReadFixture(fixture), 64, 64),
            "grayscale-halves.jpg" => Clip(ReadFixture(fixture), 64, 48),
            _ => throw new ArgumentException("Unknown report thumbnail fixture."),
        };
        Assert.True(thumbnail.Width > 0 && thumbnail.Height > 0);
        Assert.Equal(thumbnail.Width * thumbnail.Height * 4, thumbnail.Pixels.Length);
        Console.WriteLine($"{thumbnail.Width}x{thumbnail.Height}:{Convert.ToBase64String(thumbnail.Pixels)}");
    }

    private static void VerifyRefusal(string defect)
    {
        byte[] valid = Encode(17, 9);
        Assert.Equal((3, 2), (Screenshot(valid, 17, 9).Width, Clip(valid, 17, 9).Height));
        switch (defect)
        {
            case "unsupported-process":
                valid[Marker(valid, 0xC0) + 1] = 0xC2;
                Assert.Throws<NotSupportedException>(() => Screenshot(valid, 17, 9));
                Assert.Throws<NotSupportedException>(() => Clip(valid, 17, 9));
                break;
            case "incomplete-scan":
                byte[] incomplete = IncompleteScan(valid);
                Assert.Throws<InvalidDataException>(() => Screenshot(incomplete, 17, 9));
                Assert.Throws<InvalidDataException>(() => Clip(incomplete, 17, 9));
                break;
            default:
                throw new ArgumentException("Unknown JPEG refusal case.");
        }
    }

    private static void VerifyStaleAbi()
    {
        byte[] jpeg = Encode(17, 9);
        var screenshot = Assert.Throws<ImageDecodeException>(() => Screenshot(jpeg, 17, 9));
        Assert.Equal(ImageDecodeStatus.BackendUnavailable, screenshot.Status);
        var failure = Assert.IsType<NativeImageBackendFailure>(screenshot.BackendFailure);
        Assert.Equal(NativeImageBackendStatus.AbiMismatch, failure.Status);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, failure.RuntimeIdentifier);
        Assert.Equal(NativeTestAbi.Stale, failure.ActualAbi);
        Assert.NotEqual(failure.ExpectedAbi, failure.ActualAbi);

        Environment.SetEnvironmentVariable(ImageCodecTestProcess.CodecVariable, "managed");
        var clip = Assert.Throws<ImageDecodeException>(() => Clip(jpeg, 17, 9));
        Assert.Equal(screenshot.Status, clip.Status);
        Assert.Equal(failure, clip.BackendFailure);
    }

    private static byte[] Encode(int width, int height, int quality = 80)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int p = (y * width + x) * 4;
                pixels[p] = (byte)((x * 11 + y * 31) & 255);
                pixels[p + 1] = (byte)((x * 23 + y * 17) & 255);
                pixels[p + 2] = (byte)((x * 7 + y * 13) & 255);
                pixels[p + 3] = 255;
            }
        return JpegWriter.Encode(pixels, width, height, quality);
    }

    private static int Marker(byte[] jpeg, byte marker)
    {
        int offset = jpeg.AsSpan().IndexOf(stackalloc byte[] { 255, marker });
        return offset >= 0 ? offset : throw new InvalidOperationException($"JPEG fixture has no marker {marker:X2}.");
    }

    private static byte[] ReadFixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "JpegThumbnail", name));

    private static ImageRgba Screenshot(byte[] jpeg, int width, int height) =>
        ReportThumbnails.FromScreenshot(new ReportImage("image/jpeg", width, height, jpeg));

    private static ImageRgba Clip(byte[] jpeg, int width, int height) =>
        ReportThumbnails.FromClipFrame(new ReportClipFrame(TimeSpan.Zero, 16.6, width, height, jpeg));
}
