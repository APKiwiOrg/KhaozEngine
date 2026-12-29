using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using KhaozEngine.Render2D;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Render2D;

public class ImageDecodeParityTests
{
    [Fact]
    public void Decode_YieldsRgbaByteCount()
    {
        byte[] png = VisualImageFixtures.Encode("png");

        ImageRgba img = ImageRgba.Decode(png);

        Assert.Equal(3, img.Width);
        Assert.Equal(2, img.Height);
        Assert.Equal(img.Width * img.Height * 4, img.Pixels.Length);
    }

    [Fact]
    public void Decode_RecoversOriginalPixels()
    {
        byte[] png = VisualImageFixtures.Encode("png");

        ImageRgba img = ImageRgba.Decode(png);

        Assert.Equal(VisualImageFixtures.Sample(), img.Pixels);
    }

    [NativeTheory]
    [InlineData("bmp")]
    [InlineData("bmp-top-down")]
    [InlineData("bmp-top-down-bitfields")]
    [InlineData("bmp-mixed-alpha")]
    [InlineData("bmp-top-down-mixed-alpha")]
    [InlineData("bmp-zero-alpha")]
    [InlineData("bmp-uniform-alpha")]
    [InlineData("gif")]
    [InlineData("hdr")]
    [InlineData("jpeg")]
    [InlineData("png")]
    [InlineData("psd")]
    [InlineData("tga")]
    public async Task NativeMatchesManagedRgbaAcrossAdmittedFormats(string format)
    {
        string managed = await ImageDecodeProcess.Run("managed", "decode", format);
        string native = await ImageDecodeProcess.Run("native", "decode", format);
        Assert.Equal(managed, native);
    }

    [NativeTheory]
    [InlineData(null)]
    [InlineData("native")]
    public async Task NativeFlatHdrConvertsEveryScanlineWithOpaqueAlpha(string? provider)
    {
        string native = await ImageDecodeProcess.Run(provider, "decode", "hdr-flat");
        Assert.Equal("3x2:/xUV/xX/Ff8VFf//KxsH/yxQdP88PDz/", native);
    }

    [Theory]
    [InlineData("hdr-flat")]
    [InlineData("hdr-flat-wide")]
    public Task ManagedDecoderRefusesFlatHdr(string format) =>
        ImageDecodeProcess.Run("managed", "flat-hdr-refusal", format);

    [NativeTheory]
    [InlineData("jpeg", "bounded")]
    [InlineData("jpeg-tiny", "bounded")]
    [InlineData("png", "bounded")]
    [InlineData("png-realloc", "bounded")]
    [InlineData("rgba8-interlace0.png", "bounded")]
    [InlineData("rgba8-interlace1.png", "bounded")]
    [InlineData("rgba16-interlace0.png", "bounded")]
    [InlineData("rgba16-interlace1.png", "bounded")]
    [InlineData("rgb444-progressive0.jpg", "bounded")]
    [InlineData("rgb444-progressive1.jpg", "bounded")]
    [InlineData("rgb420-progressive0.jpg", "bounded")]
    [InlineData("rgb420-progressive1.jpg", "bounded")]
    [InlineData("palette2.png", "bounded")]
    [InlineData("png-expansion", "bounded-expansion")]
    [InlineData("png-bad-tail", "native-prefix")]
    [InlineData("png-cgbi", "unsupported")]
    [InlineData("png-truncated-idat", "invalid-envelope")]
    [InlineData("png-truncated-ancillary", "invalid-envelope")]
    [InlineData("png-missing-iend", "invalid-envelope")]
    [InlineData("png-trailing-bytes", "after-iend")]
    [InlineData("jpeg-padded", "bounded")]
    [InlineData("jpeg-lossless-before-sof", "unsupported")]
    [InlineData("rgba16-interlace1.png", "composed-boundary")]
    [InlineData("webp-fallback", "texture-override")]
    [InlineData("duplicate-images", "invalid-document")]
    [InlineData("two-images", "budget-release")]
    [InlineData("map-material", "composed-count")]
    [InlineData("map-tiers", "composed-count")]
    [InlineData("corrupt-image", "absent-map")]
    public async Task BoundedDecodeMatchesManagedAtTheDeclaredAllowance(string format, string scenario)
    {
        string managed = await ImageDecodeProcess.Run("managed", scenario, format);
        string native = await ImageDecodeProcess.Run("native", scenario, format);
        Assert.Equal(managed, native);
    }

    [NativeFact]
    public async Task ComposedStartupIconAndWorkerDecodeShareTheFrozenProvider()
    {
        string result = await ImageDecodeProcess.Run(null, "startup-icon");
        Assert.Equal(Convert.ToBase64String(VisualImageFixtures.Sample()), result);
    }

    [NativeTheory]
    [InlineData(null)]
    [InlineData("managed")]
    [InlineData("native")]
    public async Task StaleAbiRefusesNativeSelectionAndLeavesManagedUsable(string? provider)
    {
        await ImageDecodeProcess.Run(provider, "stale-abi");
    }

    [Fact]
    public Task Missing_library_is_visible_to_ordinary_and_strict_model_callers() =>
        NativeTestProcess.RunWithNativeAsset(typeof(ImageDecodeProcess).Assembly,
            new Dictionary<string, string?> { [ImageCodecTestProcess.CodecVariable] = "native" }, null, "missing-model-library");

    [NativeTheory]
    [InlineData("missing-pixels", ImageDecodeStatus.Invalid)]
    [InlineData("pnm", ImageDecodeStatus.Unsupported)]
    public void ProbeAndDecodeDistinguishMalformedPixelsFromUnsupportedFormat(string input, ImageDecodeStatus status)
    {
        if (input == "pnm")
        {
            byte[] pnm = "P6\n1 1\n255\nabc"u8.ToArray();
            Assert.Equal(status, Assert.Throws<ImageDecodeException>(() => NativeVisualImageCodec.Probe(pnm)).Status);
            return;
        }

        byte[] png = VisualImageFixtures.Encode("png");
        byte[] header = png[..41];
        var info = NativeVisualImageCodec.Probe(header);
        Assert.Equal((VisualImageFixtures.Width, VisualImageFixtures.Height), (info.Width, info.Height));
        var pixels = new byte[info.RgbaBytes];
        byte[] untouched = Filled(pixels);
        Assert.Equal(status, Assert.Throws<ImageDecodeException>(() =>
            NativeVisualImageCodec.DecodeInto(header, pixels, info.Width, info.Height)).Status);
        Assert.Equal(untouched, pixels);
        NativeVisualImageCodec.DecodeInto(png, pixels, info.Width, info.Height);
        Assert.Equal(VisualImageFixtures.Sample(), pixels);
    }

    [NativeTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecodeDoesNotPublishAnUnadmittedRaster(bool resize)
    {
        byte[] png = VisualImageFixtures.Encode("png");
        var info = NativeVisualImageCodec.Probe(png);
        var pixels = new byte[info.RgbaBytes];
        byte[] untouched = Filled(pixels);
        var failure = Assert.Throws<ImageDecodeException>(() =>
        {
            if (resize)
                NativeVisualImageCodec.DecodeInto(png, pixels, info.Height, info.Width);
            else
                NativeVisualImageCodec.DecodeInto(png, pixels.AsSpan(0, pixels.Length - 1), info.Width, info.Height);
        });
        Assert.Equal(resize ? ImageDecodeStatus.Invalid : ImageDecodeStatus.CapacityExceeded, failure.Status);
        Assert.Equal(untouched, pixels);
        NativeVisualImageCodec.DecodeInto(png, pixels, info.Width, info.Height);
        Assert.Equal(VisualImageFixtures.Sample(), pixels);
    }

    [NativeTheory]
    [InlineData("png-realloc", "allocator")]
    [InlineData("png-expansion", "allocator")]
    [InlineData("png-expansion", "facade")]
    public Task PngBudgetRefusalReportsRequiredPeak(string format, string entryPoint)
    {
        if (entryPoint == "facade")
            return ImageDecodeProcess.Run("native", "facade-native-refusal", format);

        byte[] png = VisualImageFixtures.Encode(format);
        ImageDecodeInfo info = ImageDecodeAdmission.Probe(png);
        int count = info.Width * info.Height;
        var pixels = new byte[count * 4];
        var measured = NativeVisualImageCodec.DecodeInto(png, pixels, info.Width, info.Height);
        long allowance = checked((long)measured.CombinedBytes - 1);
        byte[] untouched = Filled(pixels);
        var failure = Assert.Throws<ImageDecodeException>(() =>
            NativeVisualImageCodec.DecodeInto(png, pixels, info.Width, info.Height, allowance, count));
        Assert.Equal(ImageDecodeStatus.CapacityExceeded, failure.Status);
        Assert.True(failure.RequiredPeakBytes > (ulong)allowance);
        Assert.Equal(untouched, pixels);
        long required = checked((long)failure.RequiredPeakBytes.GetValueOrDefault());
        var peak = NativeVisualImageCodec.DecodeInto(png, pixels, info.Width, info.Height, required, count);
        Assert.Equal((ulong)required, peak.CombinedBytes);
        Assert.Equal(VisualImageFixtures.Sample(), pixels);
        return Task.CompletedTask;
    }

    [NativeFact]
    public Task BoundedHeaderRejectionDoesNotEnterTheNativePixelPath() =>
        ImageDecodeProcess.Run("native", "header-refusal");

    private static byte[] Filled(byte[] pixels)
    {
        Array.Fill(pixels, (byte)71);
        return (byte[])pixels.Clone();
    }
}
