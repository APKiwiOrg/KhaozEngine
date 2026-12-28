using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

internal sealed partial class CandidateFixture : IDisposable
{
    internal enum Command : byte
    {
        LoseNextSubmit = 0,
        FailNextIdle = 1,
        HoldBlockingWait = 2,
        AwaitBlockingWait = 3,
        ReleaseBlockingWait = 4,
        ReportValidationError = 5,
        NoDevices = 6,
        RejectAdapters = 7,
        RequireSyncValidation = 8,
        RequireValidationOff = 9,
        HoldSubmit = 10,
        AwaitSubmit = 11,
        ReleaseSubmit = 12,
        ReleaseOnlyWaitedSubmissions = 14,
        DisableFloatControls = 15,
        HoldShaderCreation = 16,
        AwaitShaderCreation = 17,
        ReleaseShaderCreation = 18,
        FailNextShaderCreation = 19,
        ObserveShaderModes = 20,
        HoldDescriptorAllocation = 21,
        AwaitDescriptorAllocation = 22,
        ReleaseDescriptorAllocation = 23,
        LimitPipelineDescriptors = 25,
        DisableBgra8Blending = 26,
        AttachmentProfile = 27,
        VertexLayoutProfile = 32,
        ObserveTransferSource = 33,
        DenyLinearMipmapFilter = 35,
        DenyMipTransferChain = 36,
        DenyMipmapBlitSource = 38,
        DenyMipmapBlitDestination = 39,
        FailNextDeviceCreation = 40,
        FailInstanceVersion = 41,
        OmitInstanceVersion = 42,
        LimitInstanceVersion = 43,
        OmitCreateInstance = 44,
        OmitInstanceExtensions = 45,
        FailNextInstanceCreation = 46,
        OmitInstanceLayers = 47,
        LoseNextCounterRead = 48,
        LimitComputeDynamicUniforms = 52,
        PortabilityBiasOn = 59,
        PortabilityBiasOff = 60,
        DenySampledStorageCombination = 61,
        DenyCubeArrays = 62,
        PermitSampledStorageQueries = 73,
        AdvertiseFourSamples = 74,
        FailNextImageCreation = 75,
        FailNextBufferCreation = 76,
        WitnessRecordedCommands = 77,
        ObserveRecordedCommands = 78,
        DisableTimestamps = 79,
        AdvertisePipelineExecutables = 80,
        OmitPipelineExecutableFeature = 81,
        ZeroExecutableStatistics = 88,
        MalformedExecutableStatistic = 89,
        RefuseNextPipelineCacheSeed = 115,
        LimitAdapterVersion = 117,
        EmptyDeviceList = 118,
        FailNextTwoBufferCreations = 119,
        ObserveReadbackCopy = 123,
        HideCoherentMemory = 124,
        ShowCoherentMemory = 125,
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void Control(Command command);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeShaderModes
    {
        internal uint Observed;
        internal uint Precise;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ReadShaderModes(out NativeShaderModes modes);

    readonly nint _library;
    readonly Control _control;

    internal CandidateFixture()
    {
        string path = Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")
            ?? throw new InvalidOperationException("The GPU fixture loader path is required.");
        _library = NativeLibrary.Load(path);
        try
        {
            _control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(_library, "gpu_fixture_control"));
        }
        catch
        {
            NativeLibrary.Free(_library);
            throw;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate uint ReadTransferSourceState();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int CompleteWork();

    internal enum TransferSource : uint { Unobserved, Live, Released }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate uint ReadRecordedCommands();

    /// <summary>Ends the armed witness and returns the commands and the transfers among them that it saw.</summary>
    internal (uint Commands, uint Transfers) RecordedCommands()
    {
        uint packed = Marshal.GetDelegateForFunctionPointer<ReadRecordedCommands>(
            NativeLibrary.GetExport(_library, "gpu_fixture_recorded_commands"))();
        return (packed & 0xffff, packed >> 16);
    }

    /// <summary>Whether the last graphics and the last compute pipeline were created from one pipeline cache.</summary>
    internal bool PipelinesShareACache()
        => Marshal.GetDelegateForFunctionPointer<ReadRecordedCommands>(
            NativeLibrary.GetExport(_library, "gpu_fixture_pipelines_share_cache"))() != 0;

    internal enum ReadbackCopy : uint { Unseen, Copied, HostOrdered }

    internal ReadbackCopy ReadbackCopyState()
        => (ReadbackCopy)Marshal.GetDelegateForFunctionPointer<ReadTransferSourceState>(
            NativeLibrary.GetExport(_library, "gpu_fixture_readback_state"))();

    internal uint InvalidatedRanges()
        => Marshal.GetDelegateForFunctionPointer<ReadTransferSourceState>(
            NativeLibrary.GetExport(_library, "gpu_fixture_invalidated_ranges"))();

    internal uint TransferSourceState()
        => Marshal.GetDelegateForFunctionPointer<ReadTransferSourceState>(
            NativeLibrary.GetExport(_library, "gpu_fixture_transfer_source_state"))();

    internal int CompleteFirstSubmission()
        => Marshal.GetDelegateForFunctionPointer<CompleteWork>(
            NativeLibrary.GetExport(_library, "gpu_fixture_complete_first_submission"))();

    internal TransferSource ObservedTransferSource() => (TransferSource)TransferSourceState();

    internal bool TryCompleteSubmittedWork()
    {
        var complete = Marshal.GetDelegateForFunctionPointer<CompleteWork>(
            NativeLibrary.GetExport(_library, "gpu_fixture_complete_submitted_work"));
        const int NotReady = 1;
        return complete() switch
        {
            0 => true,
            NotReady => false,
            int result => throw new InvalidOperationException(
                $"The fixture could not complete submitted work (Vulkan result {result})."),
        };
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate float ReadSamplerBias();

    internal float SamplerLodBias()
        => Marshal.GetDelegateForFunctionPointer<ReadSamplerBias>(
            NativeLibrary.GetExport(_library, "gpu_fixture_sampler_lod_bias"))();

    internal void Invoke(Command command) => _control(command);

    internal (GpuShaderStages Observed, GpuShaderStages Precise) ShaderModes()
    {
        var read = Marshal.GetDelegateForFunctionPointer<ReadShaderModes>(
            NativeLibrary.GetExport(_library, "gpu_fixture_shader_modes"));
        read(out var modes);
        return ((GpuShaderStages)modes.Observed, (GpuShaderStages)modes.Precise);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    unsafe delegate nuint ReadComputeModule(byte* bytes, nuint capacity);

    internal unsafe byte[] ComputeModule()
    {
        var read = Marshal.GetDelegateForFunctionPointer<ReadComputeModule>(
            NativeLibrary.GetExport(_library, "gpu_fixture_compute_module"));
        byte[] bytes = new byte[checked((int)read(null, 0))];
        fixed (byte* buffer = bytes)
        {
            if (read(buffer, (nuint)bytes.Length) != (nuint)bytes.Length)
                throw new InvalidOperationException("The observed compute module changed during the read.");
        }
        return bytes;
    }

    public void Dispose() => NativeLibrary.Free(_library);
}
