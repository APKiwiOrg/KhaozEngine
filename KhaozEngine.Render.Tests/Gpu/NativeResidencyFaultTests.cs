using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.MapDoc;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed unsafe class NativeResidencyFaultTests
{
    const byte DelayImageFailure = 110, DelayDescriptorFailure = 111, DelayBufferFailure = 114, DelaySubmissionFailure = 116;
    // Two of these end inside a map, so its rows are written in more than one call.
    const long Step = 1700;

    [StructLayout(LayoutKind.Sequential)]
    struct Creations { internal uint Images, Buffers, DescriptorSets, Pipelines; }

    [StructLayout(LayoutKind.Sequential)]
    struct LiveObjects { internal uint Images, DescriptorSets; }

    /// <summary>The device with the fixture loader in front of it, which refuses what it is told to and counts what lives.</summary>
    sealed class FaultyDevice : IDisposable
    {
        readonly nint _fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        readonly GpuDeviceContext _gpu = NativeRendererParityTests.OpenCandidate();

        internal CppGpuDevice Device => Assert.IsType<CppGpuDevice>(_gpu.GpuDevice);

        internal void Control(byte command) =>
            ((delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(_fixture, "gpu_fixture_control"))(command);

        /// <summary>The images, buffers, descriptor sets and submissions asked for so far.</summary>
        internal uint[] Requests()
        {
            Creations created = default;
            ((delegate* unmanaged[Cdecl]<Creations*, void>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_creations"))(&created);
            return [created.Images, created.Buffers, created.DescriptorSets,
                ((delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_submissions"))()];
        }

        internal (uint Images, uint Buffers, uint Sets) Live()
        {
            LiveObjects live = default;
            ((delegate* unmanaged[Cdecl]<LiveObjects*, void>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_live_objects"))(&live);
            return (live.Images, ((delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(_fixture, "gpu_fixture_count_live_buffers"))(), live.DescriptorSets);
        }

        public void Dispose()
        {
            _gpu.Dispose();
            NativeLibrary.Free(_fixture);
        }
    }

    /// <summary>One scene that uploads the same input again and again.</summary>
    sealed class Uploads(FaultyDevice faulty, RendererKind renderer) : IDisposable
    {
        readonly IGpuTexture _texture = faulty.Device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        IGpuFramebuffer? _target;
        Scene3D? _scene;

        internal Scene3D Scene => _scene ??= new(faulty.Device, (_target = faulty.Device.Factory.CreateFramebuffer(null, _texture)).Outputs, renderer: renderer);
        internal NativeUploadReservation Reservation { get; private set; } = null!;

        internal SceneResourceHandle Load(SceneUploadData data)
        {
            Reservation = new(Scene.MeasureResourceUpload(data));
            using var upload = Scene.PrepareResourceUpload(data, Reservation);
            while (upload.Advance(Step) > 0) { }
            faulty.Device.WaitForIdle();
            Assert.True(upload.Ready);
            return upload.Publish();
        }

        internal void Settle()
        {
            for (int frame = 0; frame < 3; frame++) { Scene.Begin(); faulty.Device.WaitForIdle(); }
        }

        public void Dispose()
        {
            _scene?.Dispose();
            _target?.Dispose();
            _texture.Dispose();
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("model", 4, 4)]
    [InlineData("pool", 0, 4)]
    public void AnAdmittedMeshIsOnTheDeviceOnce(string input, uint images, uint buffers)
    {
        var data = input == "model" ? UploadStage.ModelData : UploadStage.PoolData;
        foreach (var renderer in new[] { RendererKind.Managed, RendererKind.Native })
        {
            using var faulty = new FaultyDevice();
            using (var uploads = new Uploads(faulty, renderer))
            {
                uploads.Scene.ReleaseResource(uploads.Load(data));
                uploads.Settle();
                var idle = faulty.Live();
                var held = uploads.Load(data);
                uploads.Settle();
                var live = faulty.Live();
                Assert.Equal((renderer, images, buffers), (renderer, live.Images - idle.Images, live.Buffers - idle.Buffers));
                uploads.Scene.ReleaseResource(held);
                uploads.Settle();
                Assert.Equal(idle, faulty.Live());
            }
            NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
        }
    }

    // What an upload asks of the device in every phase is refused once: its images, its buffers and those that carry
    // its ranges, the sets of its material, and the submissions of its ranges and chains.
    [NativeRendererFaultTheory]
    [InlineData(0, DelayImageFailure)]
    [InlineData(1, DelayBufferFailure)]
    [InlineData(2, DelayDescriptorFailure)]
    [InlineData(3, DelaySubmissionFailure)]
    public void ARefusedUploadLeavesNothingAndItsRetryPublishes(int kind, byte fault)
    {
        using var faulty = new FaultyDevice();
        using (var uploads = new Uploads(faulty, RendererKind.Native))
        {
            var data = UploadStage.ModelData;
            uint requests = 0;
            // The first upload also creates what later ones share, so the second one is counted.
            for (int warm = 0; warm < 2; warm++)
            {
                uint before = faulty.Requests()[kind];
                var loaded = uploads.Load(data);
                requests = faulty.Requests()[kind] - before;
                uploads.Scene.ReleaseResource(loaded);
                uploads.Settle();
            }
            var idle = faulty.Live();
            Assert.True(requests > 0);
            for (uint request = 1; request <= requests; request++)
            {
                for (uint i = 0; i < request; i++) faulty.Control(fault);
                var refusal = Assert.Throws<NativeRendererException>(() => uploads.Load(data));
                Assert.Equal(NativeRendererRefusal.AssetGpuFailure, refusal.Reason);
                uploads.Settle();
                Assert.Equal((1, 1), (uploads.Reservation.ReleaseCount, uploads.Reservation.DisposeCount));
                Assert.Equal((0, 0), (uploads.Scene.LiveMeshCount, uploads.Scene.ResidentMaterialTextureCount));
                // The device lets go of the transfer memory that a refused submission carried, until the retry asks again.
                var left = faulty.Live();
                Assert.Equal((idle.Images, idle.Sets), (left.Images, left.Sets));
                Assert.InRange(left.Buffers, 0u, idle.Buffers);

                var retried = uploads.Load(data);
                Assert.NotEqual(0ul, uploads.Scene.NativeResource(uploads.Scene.ResourceMesh(retried)).Token);
                uploads.Scene.ReleaseResource(retried);
                uploads.Settle();
                Assert.Equal(idle, faulty.Live());
            }
        }
        NativeShadowAssetAbiTests.CheckValidation(faulty.Device);
    }
}
