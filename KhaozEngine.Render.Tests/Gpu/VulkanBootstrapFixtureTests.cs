using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using Silk.NET.Core.Loader;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class VulkanBootstrapFixtureTests
{
    static readonly VulkanInstanceKey Headless =
        new(Windowed: false, Window: default, Validation: VulkanValidationMode.Off);

    [VulkanAuditFixtureFact]
    public void LoaderReferencesAreReleasedAcrossBootstrapExits()
    {
        using var audit = VulkanTestAudit.Enter(VulkanTestPurpose.ValidationFixture);
        using (var loader = new ObservedLibraryLoader())
        {
            Assert.Null(VulkanSupportProbe.MissingRequirement(loader));
            Assert.Equal((1, 1), loader.References);
            using (var instance = VulkanInstance.CreateNative(Headless, loader))
                Assert.Equal((2, 1), loader.References);
            Assert.Equal((2, 2), loader.References);
        }

        var refuse = VulkanTestProvider.RefuseInstanceCreation!;
        refuse(1);
        try
        {
            using var loader = new ObservedLibraryLoader();
            Assert.Equal(VulkanBackendCreationRefusal.DriverMissing, VulkanSupportProbe.MissingRequirement(loader)?.Reason);
            Assert.Equal((1, 1), loader.References);

            var error = Assert.Throws<VulkanResultException>(() => VulkanInstance.CreateNative(Headless, loader));
            Assert.Equal(VulkanResultRefusal.NativeCallFailed, error.Reason);
            Assert.Equal(VulkanGlobalEntryPoints.CreateInstanceName, error.Call);
            Assert.Equal((int)Result.ErrorIncompatibleDriver, error.ResultCode);
            Assert.Equal((2, 2), loader.References);
        }
        finally
        {
            refuse(0);
        }
    }

    sealed class ObservedLibraryLoader : LibraryLoader, IDisposable
    {
        readonly List<nint> _open = [];
        int _opened;
        int _closed;

        internal (int Opens, int Closes) References => (_opened, _closed);

        protected override nint CoreLoadNativeLibrary(string name)
        {
            if (!NativeLibrary.TryLoad(name, out nint handle)) return 0;

            _open.Add(handle);
            _opened++;
            return handle;
        }

        protected override nint CoreLoadFunctionPointer(nint handle, string name)
            => NativeLibrary.TryGetExport(handle, name, out nint address) ? address : 0;

        protected override void CoreFreeNativeLibrary(nint handle)
        {
            Assert.True(_open.Remove(handle));
            NativeLibrary.Free(handle);
            _closed++;
        }

        public void Dispose()
        {
            foreach (nint handle in _open)
                NativeLibrary.Free(handle);
            _open.Clear();
        }
    }
}

internal sealed class VulkanAuditFixtureFactAttribute : FactAttribute
{
    public VulkanAuditFixtureFactAttribute()
    {
        if (VulkanTestProvider.RefuseInstanceCreation is null)
            Skip = "the Vulkan audit fixture is unavailable";
    }
}
