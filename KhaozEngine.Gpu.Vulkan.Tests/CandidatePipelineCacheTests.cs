using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PipelineCacheStartsTheNextDeviceWarm(bool compute, bool frozen)
    {
        using var cache = new PipelineCacheFolder();
        for (int run = 0; run < 2; run++)
        {
            using var device = Assert.IsType<CppGpuDevice>(frozen ? OpenFrozen(cache) : Open());
            Assert.Equal(run == 0 ? 0 : new FileInfo(cache.File).Length, device.PipelineCache!.SeedBytes);
            Assert.Equal(cache.Path, Path.GetDirectoryName(device.PipelineCache.Path));
            Assert.Contains(new("cache.pipeline", device.PipelineCache.Path), device.DiagnosticConfiguration.ObservationOptions);
            BuildPipeline(device, compute);
            AssertValidated(device);
        }
    }

    static IGpuDevice OpenFrozen(PipelineCacheFolder cache)
    {
        var provider = new CppVulkanProvider();
        var settings = provider.ResolveHeadlessSettings(new GpuPipelineDiagnosticRequest(false, false));
        using var moved = cache.Rename("off");
        return provider.CreateHeadless(settings).Device;
    }

    [NativeTheory]
    [InlineData("corrupt")]
    [InlineData("foreign")]
    public void PipelineCacheReplacesAFileFromElsewhere(string defect)
    {
        using var cache = new PipelineCacheFolder();
        using (var device = Open()) BuildPipeline(device, compute: true);
        byte[] saved = File.ReadAllBytes(cache.File);
        byte[] damaged = (byte[])saved.Clone();
        const int vendorOffset = 8;
        if (defect == "foreign") BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(vendorOffset), 0xfffffffe);
        else damaged.AsSpan().Fill(0xa5);
        File.WriteAllBytes(cache.File, damaged);

        using (var device = Assert.IsType<CppGpuDevice>(Open()))
        {
            Assert.Equal(0, device.PipelineCache!.SeedBytes);
            BuildPipeline(device, compute: true);
            AssertValidated(device);
        }
        Assert.Equal(saved.AsSpan(0, VulkanPipelineCacheFile.HeaderLength),
            File.ReadAllBytes(cache.File).AsSpan(0, VulkanPipelineCacheFile.HeaderLength));
    }

    [NativeFact]
    public void PipelineCacheTurnedOffOpensNoFile()
    {
        using var cache = new PipelineCacheFolder("off");
        using var device = Assert.IsType<CppGpuDevice>(Open());
        BuildPipeline(device, compute: true);
        Assert.Null(device.PipelineCache);
        Assert.Contains(new("cache.pipeline", "disabled"), device.DiagnosticConfiguration.ObservationOptions);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task PipelineCacheOfAWindowIsWrittenOnlyOnceItsWorkFinished()
        => RunWindowFrameFixture("window-pipeline-cache-fixture");

    static int VerifyWindowPipelineCache()
    {
        using var cache = new PipelineCacheFolder();
        VerifyWindowFrameFixture(WindowFrameFixture.HeldAcquire, device =>
        {
            SubmitWithSeededCache(device);
            using var log = new LogCapture();
            VerifyWindowCloseRetry(Assert.IsType<CppGpuWindowDevice>(device), NativeLibraryGate.Require(), heldAcquire: true);
            Assert.Equal(1, log.Count(LogLevel.Warn, nameof(VulkanPipelineCacheSave)));
        });
        Assert.Empty(Directory.GetFiles(cache.Path));

        VerifyWindowFrameFixture(WindowFrameFixture.Rendering, SubmitWithSeededCache);
        Assert.Equal("window frame driver"u8, File.ReadAllBytes(cache.File).AsSpan(VulkanPipelineCacheFile.HeaderLength));
        return 0;
    }

    static unsafe void SubmitWithSeededCache(IGpuDevice device)
    {
        byte seed = 1;
        khaoz_gpu_refusal refusal;
        ulong handle = Assert.IsType<CppGpuWindowDevice>(device).Handle;
        Assert.Equal(0, KhaozNative.khaoz_gpu_device_seed_pipeline_cache(handle, &seed, sizeof(byte), &refusal));
        using var writer = RecordClear(device, Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer));
        device.Submit(writer);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void PipelineCacheDiscardsASeedTheDriverRefuses()
    {
        using var fixture = new CandidateFixture();
        using var cache = new PipelineCacheFolder();
        using (var device = Open()) BuildPipeline(device, compute: true);
        Assert.True(File.Exists(cache.File));

        fixture.Invoke(CandidateFixture.Command.RefuseNextPipelineCacheSeed);
        using (var device = Assert.IsType<CppGpuDevice>(Open()))
        {
            Assert.Equal(0, device.PipelineCache!.SeedBytes);
            Assert.Empty(Directory.GetFiles(cache.Path));
            BuildPipeline(device, compute: false);
            BuildPipeline(device, compute: true);
            Assert.True(fixture.PipelinesShareACache());
        }
        Assert.True(File.Exists(cache.File));
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(false)]
    [InlineData(true)]
    public void PipelineCacheOfALostDeviceIsNeverWritten(bool lostWhileClosing)
    {
        using var log = new LogCapture();
        using var fixture = new CandidateFixture();
        using var cache = new PipelineCacheFolder();
        using (var device = Open())
        {
            BuildPipeline(device, compute: true);
            using var commands = device.Factory.CreateCommandList();
            commands.Begin();
            commands.End();
            if (lostWhileClosing)
            {
                device.Submit(commands);
                fixture.Invoke(CandidateFixture.Command.LoseNextCounterRead);
            }
            else
            {
                fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
                device.Submit(commands);
            }
        }
        Assert.Equal(0, log.Count(LogLevel.Warn, nameof(VulkanPipelineCacheSave)));
        Assert.Empty(Directory.GetFiles(cache.Path));
    }

    static void BuildPipeline(IGpuDevice device, bool compute)
    {
        var factory = device.Factory;
        if (compute)
        {
            using var program = factory.CreateComputeShader(EmptyComputeProgram("cache"));
            factory.CreateComputePipeline(new(program)).Dispose();
            return;
        }
        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)).Dispose();
    }

    /// <summary>Points the pipeline cache variable at an empty folder until disposed.</summary>
    sealed class PipelineCacheFolder : IDisposable
    {
        readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ke-vk-pipeline-cache-");
        readonly Variable _setting;

        internal PipelineCacheFolder(string? setting = null) => _setting = Rename(setting ?? _folder.FullName);

        internal string Path => _folder.FullName;
        internal string File => Assert.Single(Directory.GetFiles(Path));

        internal Variable Rename(string value) => new(value);

        public void Dispose()
        {
            _setting.Dispose();
            _folder.Delete(recursive: true);
        }

        internal sealed class Variable : IDisposable
        {
            readonly string? _previous = Environment.GetEnvironmentVariable(VulkanPipelineCacheFile.EnvVarName);
            internal Variable(string value) => Environment.SetEnvironmentVariable(VulkanPipelineCacheFile.EnvVarName, value);
            public void Dispose() => Environment.SetEnvironmentVariable(VulkanPipelineCacheFile.EnvVarName, _previous);
        }
    }
}
