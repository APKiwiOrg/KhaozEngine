using System;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using Silk.NET.Core.Loader;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// DECISION V-N1, V-N2 and V-N6: the ONE <c>VkInstance</c> this process ever has, refcounted, created on the
    /// first device and destroyed with the last.
    /// <para>
    /// Instance creation asks the loader for its version and requires the Vulkan 1.3 floor.
    /// </para>
    /// <para>
    /// <b>A MISSING LAYER OR EXTENSION IS DROPPED WITH A WARNING outside CI.</b>
    /// <c>vkCreateInstance</c> fails outright on a layer or extension that is not installed, so requesting
    /// <c>VK_LAYER_KHRONOS_validation</c> on a machine without the validation layers would stop the app starting
    /// for somebody who is by definition mid-diagnosis. Both lists are checked against what the loader actually
    /// enumerates and the absent entries are dropped, which is the same shape the Direct3D 11 debug layer's
    /// retry-without takes. Validation-enabled CI additionally requires the messenger before accepting the
    /// instance, so a missing diagnostics producer cannot silently pass a validation job.
    /// </para>
    /// <para>
    /// <b>THIS IS NOT THE PROBE'S INSTANCE.</b> <see cref="VulkanSupportProbe"/> creates and destroys its own
    /// throwaway one, because it has to answer before any device exists, and it takes no lease: the lifecycle
    /// test asserts that asking the probe leaves the shared refcount at zero.
    /// </para>
    /// </summary>
    internal sealed unsafe class VulkanInstance : IDisposable
    {
        static readonly ILogger log = Log.For<VulkanInstance>();

        // The process-wide refcount. The bookkeeping lives in VulkanInstanceRefCount, over an injected factory,
        // which is what makes the create-and-destroy-many-devices lifecycle testable without a loader.
        static readonly VulkanInstanceRefCount<VulkanInstance> _shared =
            new(static key => CreateNative(key), static instance => instance.Dispose());

        bool _disposed;

        internal VulkanInstance(Vk api, Instance handle, uint apiVersion, VulkanInstanceValidation validation,
            VulkanDebugMessenger? messenger, string[] extensions, VulkanSurfaceMaintenance surfaceMaintenance)
        {
            Api = api;
            Handle = handle;
            ApiVersion = apiVersion;
            Validation = validation.RequestedMode;
            ValidationConfiguration = validation;
            Messenger = messenger;
            EnabledExtensions = Array.AsReadOnly(extensions);
            SurfaceMaintenance = surfaceMaintenance;
        }

        /// <summary>The loaded Vulkan entry points. One <c>Vk</c> for the instance, shared by every device on
        /// it.</summary>
        internal Vk Api { get; }
        internal VulkanSurfaceMaintenance SurfaceMaintenance { get; }

        /// <summary>The instance handle itself.</summary>
        internal Instance Handle { get; }

        /// <summary>The Vulkan API version requested when creating the instance.</summary>
        internal uint ApiVersion { get; }

        internal IReadOnlyList<string> EnabledExtensions { get; }

        /// <summary>The requested validation rung. An unavailable layer is dropped during creation.</summary>
        internal VulkanValidationMode Validation { get; }

        /// <summary>The requested mode, enabled instance layers and enabled validation features, fixed for the
        /// instance lifetime and shared by native creation and diagnostic identity.</summary>
        internal VulkanInstanceValidation ValidationConfiguration { get; }

        /// <summary>The debug-utils messenger, or null when validation is off or the loader could not supply it.
        /// Object naming and the strict latch both go through it.</summary>
        internal VulkanDebugMessenger? Messenger { get; }

        /// <summary>How many devices currently hold the shared instance. THE number the lifecycle test asserts
        /// reaches zero, and the one the probe must not move.</summary>
        internal static int LeaseCount => _shared.Count;

        /// <summary>Whether a shared instance currently exists. A count of zero and a live instance is exactly the
        /// failure the lifecycle test is written to catch, so the two are asked separately.</summary>
        internal static bool IsLive => _shared.IsLive;

        /// <summary>Claim the shared instance for <paramref name="key"/>, creating it when this is the first
        /// device. Release the lease to give the claim up.</summary>
        internal static VulkanInstanceLease<VulkanInstance> Acquire(in VulkanInstanceKey key)
            => _shared.Acquire(key);

        /// <summary>Destroy the instance. Called by the refcount when the last lease goes, never directly: a
        /// device that destroyed the instance itself would take every other device's with it.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                DestroyNative(Api, Handle, Messenger);
            }
            finally
            {
                Api.Dispose();
            }
        }

        // Fault injection takes only the loader failure and delegates to the native catch's refusal.
        internal static void RefuseLoaderFailureForTests(Exception ex)
        {
            throw new VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal.LoaderUnavailable,
                "The native Vulkan backend cannot create a device on this machine: no Vulkan loader could be "
                + $"resolved ({ex.GetType().Name}: {ex.Message}). This is a statement about the MACHINE and "
                + "not about the package, so read GpuBackendSelector.IsBackendSupported to ask the same "
                + "question without a device. macOS is the expected case in this fleet: there is no Vulkan "
                + "loader there, this package loads harmlessly, and phase 4 of the native GPU program brings "
                + "a real Metal backend.", ex)
            { LoaderExceptionType = ex.GetType(), Probe = "GpuBackendSelector.IsBackendSupported" };
        }


        internal static VulkanInstance CreateNative(VulkanInstanceKey key, LibraryLoader? loader = null)
        {
            Vk vk;
            try
            {
                vk = VulkanInstanceBinding.Open(loader);
            }
            catch (Exception ex)
            {
                // Keep the loader's exception type in the diagnostic refusal.
                RefuseLoaderFailureForTests(ex);
                throw;
            }

            try
            {
                return CreateBound(vk, key);
            }
            catch
            {
                vk.Dispose();
                throw;
            }
        }

        static VulkanInstance CreateBound(Vk vk, VulkanInstanceKey key)
        {
            uint apiVersion = VulkanInstanceVersion.Require(vk);
            if (!VulkanGlobalEntryPoints.TryLoad(vk, out var globals, out VulkanMissingRequirement missing))
                throw VulkanBackendCreationChecks.ThisMachineCannot(missing);
            var enumerateLayers = VulkanGlobalEntryPoints.RequireLayerEnumerator(vk);

            VulkanValidationMode validation = key.Validation;
            IReadOnlyList<string> wantedExtensions = key.Windowed
                ? VulkanInstanceLayout.WindowedInstanceExtensions(key.Window, validation)
                : VulkanInstanceLayout.HeadlessInstanceExtensions(validation);

            HashSet<string> availableExtensions = EnumerateExtensionNames(globals);
            var enabledExtensions = new List<string>(Available(wantedExtensions, availableExtensions, "instance extension"));
            var surfaceMaintenance = key.Windowed
                ? VulkanPresentFenceSupport.EnableInstanceExtensions(enabledExtensions, availableExtensions)
                : VulkanSurfaceMaintenance.None;
            string[] extensions = enabledExtensions.ToArray();
            string[] layers = Available(VulkanInstanceLayout.InstanceLayers(validation),
                EnumerateLayerNames(enumerateLayers), "instance layer");

            if (VulkanValidation.WantsMessenger(validation) && Array.IndexOf(layers, VulkanValidation.LayerName) < 0)
            {
                log.Warn(VulkanValidation.LayerUnavailableWarning(validation));
            }

            VulkanInstanceValidation configuration = VulkanInstanceValidation.Select(validation, layers);
            Instance handle = Create(globals, apiVersion, extensions, layers, configuration.EnabledFeatures.AsSpan());

            VulkanDebugMessenger? messenger = null;
            try
            {
                vk.CurrentInstance = handle;
                messenger = VulkanValidation.WantsMessenger(validation)
                    && Array.IndexOf(extensions, ExtDebugUtils.ExtensionName) >= 0
                        ? VulkanDebugMessenger.TryCreate(vk, handle, validation)
                        : null;
                VulkanValidationRequirements.RequireMessenger(validation, messenger is not null,
                    Environment.GetEnvironmentVariable("CI"));

                if (messenger is not null) log.Info("Vulkan validation debug-utils messenger created.");
                if (validation != VulkanValidationMode.Off) log.Info(VulkanValidation.ActiveDescription(validation));

                return new VulkanInstance(vk, handle, apiVersion, configuration, messenger, extensions,
                    surfaceMaintenance);
            }
            catch
            {
                DestroyNative(vk, handle, messenger);
                throw;
            }
        }

        static void DestroyNative(Vk vk, Instance handle, VulkanDebugMessenger? messenger)
        {
            try
            {
                messenger?.Dispose();
            }
            finally
            {
                vk.DestroyInstance(handle, null);
            }
        }

        // vkCreateInstance itself, with everything it needs pinned. The unmanaged string arrays are freed on every
        // path including the throwing one: a failed creation that leaked its own argument list would leak once per
        // failed attempt, and the failed-attempt path is the one a fallback retries.
        static Instance Create(VulkanGlobalEntryPoints globals, uint apiVersion, string[] extensions, string[] layers,
            ReadOnlySpan<ValidationFeatureEnableEXT> enabledFeatures)
        {
            nint applicationName = SilkMarshal.StringToPtr("KhaozEngine");
            nint extensionNames = SilkMarshal.StringArrayToPtr(extensions);
            nint layerNames = SilkMarshal.StringArrayToPtr(layers);

            try
            {
                var applicationInfo = new ApplicationInfo(
                    sType: StructureType.ApplicationInfo,
                    pApplicationName: (byte*)applicationName,
                    applicationVersion: 1,
                    pEngineName: (byte*)applicationName,
                    engineVersion: 1,
                    apiVersion: apiVersion);

                // The retained feature list is also the native pNext payload. A missing validation layer
                // leaves it empty, so diagnostics never claim a validation feature that could not run.
                fixed (ValidationFeatureEnableEXT* values = enabledFeatures)
                {
                    var validationFeatures = new ValidationFeaturesEXT(
                        sType: StructureType.ValidationFeaturesExt,
                        enabledValidationFeatureCount: (uint)enabledFeatures.Length,
                        pEnabledValidationFeatures: values);

                    var createInfo = new InstanceCreateInfo(
                        sType: StructureType.InstanceCreateInfo,
                        pNext: enabledFeatures.IsEmpty ? null : &validationFeatures,
                        pApplicationInfo: &applicationInfo,
                        enabledExtensionCount: (uint)extensions.Length,
                        ppEnabledExtensionNames: (byte**)extensionNames,
                        enabledLayerCount: (uint)layers.Length,
                        ppEnabledLayerNames: (byte**)layerNames);

                    VulkanResultCodes.Require(globals.CreateInstance(in createInfo, out Instance instance),
                        VulkanGlobalEntryPoints.CreateInstanceName);
                    return instance;
                }
            }
            finally
            {
                SilkMarshal.Free(layerNames);
                SilkMarshal.Free(extensionNames);
                SilkMarshal.Free(applicationName);
            }
        }

        // The intersection of what was asked for and what the loader has, with every drop named. Naming them is
        // the whole value: an instance created without the debug-utils extension and a session that reports no
        // validation messages look identical from the outside, and one of those is a machine problem the tester
        // can fix in a minute.
        static string[] Available(IReadOnlyList<string> wanted, HashSet<string> present, string what)
        {
            var kept = new List<string>(wanted.Count);
            foreach (string name in wanted)
            {
                if (present.Contains(name)) kept.Add(name);
                else
                {
                    log.Warn($"The native Vulkan backend asked for the {what} '{name}' and this loader does not "
                        + "offer it, so it was dropped and the instance was created without it. Requesting it "
                        + "anyway would fail instance creation outright, which is a worse answer than going "
                        + "without a diagnostic.");
                }
            }
            return kept.ToArray();
        }

        static HashSet<string> EnumerateExtensionNames(VulkanGlobalEntryPoints globals)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);

            uint count = 0;
            Result counted = globals.EnumerateExtensions(&count, null);
            if ((counted != Result.Success && counted != Result.Incomplete) || count == 0) return names;

            var properties = new ExtensionProperties[count];
            fixed (ExtensionProperties* handles = properties)
            {
                Result filled = globals.EnumerateExtensions(&count, handles);
                if (filled != Result.Success && filled != Result.Incomplete) return names;

                for (uint i = 0; i < count; i++)
                {
                    string? name = SilkMarshal.PtrToString((nint)handles[i].ExtensionName);
                    if (!string.IsNullOrEmpty(name)) names.Add(name);
                }
            }
            return names;
        }

        static HashSet<string> EnumerateLayerNames(delegate* unmanaged<uint*, LayerProperties*, Result> enumerate)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);

            uint count = 0;
            Result counted = enumerate(&count, null);
            if ((counted != Result.Success && counted != Result.Incomplete) || count == 0) return names;

            var properties = new LayerProperties[count];
            fixed (LayerProperties* handles = properties)
            {
                Result filled = enumerate(&count, handles);
                if (filled != Result.Success && filled != Result.Incomplete) return names;

                for (uint i = 0; i < count; i++)
                {
                    string? name = SilkMarshal.PtrToString((nint)handles[i].LayerName);
                    if (!string.IsNullOrEmpty(name)) names.Add(name);
                }
            }
            return names;
        }
    }
}
