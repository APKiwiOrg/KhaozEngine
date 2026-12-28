using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Where the default cache folder is for accounts that lack a data folder or a home.</summary>
[Trait("Issue", "2290")]
public sealed class GpuCacheHomeTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ke-cache-home-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [LinuxTheory]
    [InlineData("home", null, "home/.local/share")]
    [InlineData("missing", "data", "data")]
    public async Task TheSecondDeviceStartsWarmWhereTheDataFolderWasMissing(string home, string? dataHome, string expected)
    {
        Directory.CreateDirectory(Path.Combine(_root, "home"));

        string saved = await Run("warm", Path.Combine(_root, home), dataHome is null ? null : Path.Combine(_root, dataHome));

        Assert.StartsWith(Path.Combine(_root, expected, "KhaozEngine"), saved, StringComparison.Ordinal);
        Assert.True(File.Exists(saved));
    }

    /// <summary>.NET names "/" as the home of an account without one, and keeps a missing or relative home as it is.</summary>
    [LinuxTheory]
    [InlineData("/", false)]
    [InlineData("//", false)]
    [InlineData("/.", false)]
    [InlineData("missing", false)]
    [InlineData("home", true)]
    public Task AnAccountWithoutAUsableHomeGetsOneWarningPerCache(string home, bool relative)
    {
        Directory.CreateDirectory(Path.Combine(_root, "home", ".local", "share"));
        string path = Path.Combine(_root, home);

        return Run("no-home", relative ? Path.GetRelativePath(AppContext.BaseDirectory, path) : path, dataHome: null);
    }

    // An armed validation lever makes the child announce itself on the output that carries the saved path.
    static Task<string> Run(string scenario, string home, string? dataHome)
        => NativeTestProcess.Run(typeof(GpuCacheHomeTests).Assembly,
            new Dictionary<string, string?> { ["HOME"] = home, ["XDG_DATA_HOME"] = dataHome, [VulkanValidation.EnvVarName] = null },
            nativeFixture: null, "gpu-cache-home", scenario);

    internal static int RunScenario(string scenario)
    {
        using var log = new LogCapture();
        var identity = new VulkanPipelineCacheIdentity(0x10DE, 0x1234, 42, new byte[16]);
        if (scenario == "warm") VerifyWarmStart(identity, log);
        else VerifyNoHome(identity, log);
        return 0;
    }

    static void VerifyWarmStart(VulkanPipelineCacheIdentity identity, LogCapture log)
    {
        var blob = new byte[VulkanPipelineCacheFile.HeaderLength + 8];
        BinaryPrimitives.WriteUInt32LittleEndian(blob, VulkanPipelineCacheFile.HeaderLength);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4), VulkanPipelineCacheFile.HeaderVersionOne);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(8), identity.VendorId);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(12), identity.DeviceId);

        VulkanPipelineCacheFile? file = VulkanPipelineCacheFile.Open(null, identity);
        Assert.NotNull(file);
        var first = new VulkanPipelineCache(new FakeVulkanPipelineApi { CacheData = blob }, file);
        Assert.False(first.WarmStart);
        Assert.True(first.Persist());
        first.Destroy();

        var second = new VulkanPipelineCache(
            new FakeVulkanPipelineApi(), VulkanPipelineCacheFile.Open(null, identity));
        Assert.True(second.WarmStart);
        Assert.Equal(blob.Length, second.SeedBytes);
        Assert.Equal(0, log.Count(LogLevel.Warn));
        Console.WriteLine(file.Path);
    }

    static void VerifyNoHome(VulkanPipelineCacheIdentity identity, LogCapture log)
    {
        string home = Environment.GetEnvironmentVariable("HOME")!;
        Assert.True(Path.IsPathRooted(home) || Directory.Exists(Path.Combine(home, ".local", "share")));

        Assert.Null(VulkanPipelineCacheFile.Open("off", identity));
        Assert.Equal(0, log.Count(LogLevel.Warn));

        for (int device = 0; device < 2; device++) Assert.Null(VulkanPipelineCacheFile.Open(null, identity));
        Assert.Equal(1, log.Count(LogLevel.Warn, nameof(GpuDiskCache)));

        for (int device = 0; device < 2; device++) Assert.Null(D3D11DxbcCache.Open(null));
        Assert.Equal(2, log.Count(LogLevel.Warn, nameof(GpuDiskCache)));
    }

    /// <summary>Only Linux takes the data folder from the environment, so only there a child can lack it.</summary>
    sealed class LinuxTheoryAttribute : TheoryAttribute
    {
        public LinuxTheoryAttribute()
        {
            if (!OperatingSystem.IsLinux()) Skip = "The system names the data folder here, not HOME.";
        }
    }
}
