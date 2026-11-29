using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Game;
using KhaozEngine.Render2D;
using Xunit;

namespace KhaozEngine.Tests.Render2D;

internal static class ImageDecodeProcess
{
    private const string CodecVariable = "KE_RUNTIME_IMAGE_CODEC";

    internal static async Task<string> Run(string provider, string scenario, string? format = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        DirectoryInfo? isolated = scenario == "stale-abi" ? Directory.CreateTempSubdirectory("ke-image-abi-") : null;
        try
        {
            string output = AppContext.BaseDirectory;
            if (isolated is not null)
            {
                StageStaleAbi(output, isolated.FullName);
                output = isolated.FullName;
            }

            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = output,
            };
            start.Environment[CodecVariable] = provider;
            if (isolated is not null)
            {
                start.Environment.Remove("LD_LIBRARY_PATH");
                start.Environment.Remove("DYLD_LIBRARY_PATH");
                start.Environment.Remove("DYLD_FALLBACK_LIBRARY_PATH");
            }
            start.ArgumentList.Add(Path.Combine(output, typeof(ImageDecodeProcess).Assembly.GetName().Name + ".dll"));
            start.ArgumentList.Add(scenario);
            if (format is not null)
                start.ArgumentList.Add(format);

            using Process child = Process.Start(start) ?? throw new InvalidOperationException("The image decode probe did not start.");
            Task<string> result = child.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> error = child.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await child.WaitForExitAsync(timeout.Token);
                Assert.True(child.ExitCode == 0, $"Image decode probe {provider}/{scenario}/{format} exited {child.ExitCode}. {await error}");
                return (await result).Trim();
            }
            catch (OperationCanceledException)
            {
                if (!child.HasExited)
                    child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
                throw;
            }
        }
        finally
        {
            isolated?.Delete(recursive: true);
        }
    }

    public static int Main(string[] args)
    {
        string provider = Environment.GetEnvironmentVariable(CodecVariable) ?? "managed";
        switch (args[0])
        {
            case "stale-abi": VerifyStaleAbi(provider); break;
            case "startup-icon": VerifyStartupIcon(); break;
            case "header-refusal": VerifyHeaderRefusal(); break;
            case "bounded-refusal": VerifyBudgetRefusal(VisualImageFixtures.Encode(args[1])); break;
            case "measure": Measure(args[1], args.Length > 2 && args[2] == "bounded"); break;
            default: PrintRaster(provider, args[1], args[0] == "bounded"); break;
        }

        return 0;
    }

    private static void PrintRaster(string provider, string format, bool bounded)
    {
        byte[] encoded = VisualImageFixtures.Encode(format, bounded);
        ImageRgba image = bounded ? DecodeAtDeclaredAllowance(encoded) : ImageRgba.Decode(encoded);
        Assert.Equal(provider == "native", RuntimeImageCodec.IsNative);
        Console.WriteLine($"{image.Width}x{image.Height}:{Convert.ToBase64String(image.Pixels)}");
    }

    private static ImageRgba DecodeAtDeclaredAllowance(byte[] encoded)
    {
        var header = ImageDecodeAdmission.Probe(encoded);
        return ImageRgba.DecodeBounded(encoded, ImageDecodeAdmission.Demand(header), checked(header.Width * header.Height));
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

    private static void VerifyStaleAbi(string provider)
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
    }

    private static void Measure(string format, bool bounded)
    {
        byte[] encoded = VisualImageFixtures.Encode(format, bounded);
        var info = NativeVisualImageCodec.Probe(encoded);
        byte[] rgba = new byte[info.RgbaBytes];
        var peak = NativeVisualImageCodec.DecodeInto(encoded, rgba, info.Width, info.Height);
        long allowance = ImageDecodeAdmission.Demand(new(info.Width, info.Height, 0, encoded.Length));
        Console.WriteLine($"{info.Width}x{info.Height} {encoded.Length} {peak.NativeBytes} {peak.CombinedBytes} " +
            $"{allowance} {Convert.ToHexString(SHA256.HashData(encoded))} {Convert.ToHexString(SHA256.HashData(rgba))}");
    }

    private static void StageStaleAbi(string output, string destination)
    {
        string library = LibraryFile("khaoz_native");
        foreach (string file in Directory.EnumerateFiles(output))
            if (Path.GetFileName(file) != library)
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        string asset = Path.Combine(destination, "runtimes", RuntimeInformation.RuntimeIdentifier, "native");
        Directory.CreateDirectory(asset);
        File.Copy(Path.Combine(output, "ImageCodecTestAssets", LibraryFile("khaoz_native_stale_abi_fixture")),
            Path.Combine(asset, library));
    }

    private static string LibraryFile(string name) => OperatingSystem.IsWindows() ? name + ".dll"
        : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";
}
