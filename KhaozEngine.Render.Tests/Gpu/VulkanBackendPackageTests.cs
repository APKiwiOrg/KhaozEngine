using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// The <c>KhaozEngine.Gpu.Vulkan</c> package as the work breakdown of
    /// <c>docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md</c> leaves it: a real registration, a real
    /// functional probe, real HEADLESS device creation, and a windowed path whose only refusals are about the
    /// MACHINE or about a window kind this backend does not serve, since row 17
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/527) built the swapchain.
    /// <para>
    /// Every test here runs on macOS, Linux and Windows alike, and unlike the Direct3D 11 package that needs no
    /// arranging at all (decision V-P1: no OS-suffixed TFM, no platform guard, no <c>NoInlining</c> bodies). The
    /// probe rows below therefore run the REAL probe on whatever machine the suite is on, and there are THREE
    /// answers it can give rather than two: no loader at all (a developer Mac), a loader with no driver behind it
    /// (a plain <c>ubuntu-latest</c> runner, the state that turned main red in CI run 31062315211), and a loader
    /// with lavapipe behind it (the Linux GPU leg). All three are a pass: what is asserted is that the probe
    /// answers, and that CREATION agrees with whatever it answered, because the answer is a fact about the
    /// machine and the contract is that asking never throws.
    /// </para>
    /// </summary>
    public sealed class VulkanBackendPackageTests
    {
        /// <summary>
        /// THE CONTRACT THAT MATTERS MOST on this backend, because the probe reaches a native loader, a driver
        /// and an ICD and any of the three can fail in ways that are not a return value. A probe that blows up
        /// and a probe that answers no are the same answer to the settings screen and the fallback that consume
        /// it, so the exception never escapes.
        /// </summary>
        [Fact]
        public void TheSupportProbe_NeverThrows_AndAnswersTheSameWayTwice()
        {
            var provider = new VulkanBackendProvider();

            bool supported = provider.IsSupported();

            // Asking twice must not change the answer. The selector caches per backend, so a probe that answered
            // differently on a second call would make the cached value depend on who asked first. It also means
            // the throwaway instance really was destroyed: a probe that leaked one would eventually stop being
            // able to create another.
            Assert.Equal(supported, provider.IsSupported());
        }

        /// <summary>
        /// The probe's own half, run for real, which is the integration this row owes. It asserts the SHAPE of
        /// the answer rather than the answer: null means this machine can run the backend, and anything else is a
        /// sentence a tester can act on. An empty or whitespace rejection would read in a session log as a
        /// machine that failed for no reason, which is why null is the only yes.
        /// </summary>
        [Fact]
        public void TheProbe_AnswersWithAReason_OnWhateverMachineThisIs()
        {
            string? missing = TryProbe();

            if (missing is null) return;   // this machine can run the native Vulkan backend
            Assert.False(string.IsNullOrWhiteSpace(missing));
        }

        /// <summary>
        /// The provider's answer IS the probe's answer, with the swallow in between. Worth pinning because those
        /// are the two halves decision V-I4 keeps apart: a machine that cannot run the backend must be reported
        /// through <see cref="GpuBackendSource.FallbackAfterFailure"/>, and the only way that stays true is if the
        /// provider's boolean tracks the probe's sentence rather than acquiring an opinion of its own.
        /// </summary>
        [Fact]
        public void TheProviderAnswer_IsExactlyTheProbeAnswer()
            => Assert.Equal(TryProbe() is null, new VulkanBackendProvider().IsSupported());

        /// <summary>
        /// THE WINDOWED PATH IS BUILT NOW, so what this row asserts is that the two refusals it CAN still make
        /// are the right two, and that neither of them is the pair decision V-I4 exists to keep apart.
        /// <para>
        /// On a machine that cannot run the backend at all, the refusal is about the MACHINE, in the same words
        /// the headless path uses, because the creation path catches it, WARNs and falls back. On a machine that
        /// can, the default request names a COCOA window, which this backend deliberately does not serve:
        /// presenting there needs MoltenVK over Metal and phase 4 of the program brings a real Metal backend
        /// instead. Neither is a wiring fault and neither is a platform guard, and both of those have their own
        /// exception types.
        /// </para>
        /// </summary>
        [Fact]
        public void WindowedCreation_RefusesForTheMachineOrForTheWindowKind()
        {
            var provider = new VulkanBackendProvider();

            var ex = Assert.Throws<VulkanBackendCreationUnsupportedException>(
                () => provider.CreateForWindow(default));

            if (TryProbe() is not null)
            {
                Assert.Equal(VulkanBackendCreationRefusal.MachineUnsupported, ex.Reason);
                Assert.Equal(TryProbe(), ex.MissingRequirement);
            }
            else
            {
                Assert.Equal(VulkanBackendCreationRefusal.CocoaSurfaceUnsupported, ex.Reason);
                Assert.Equal(GpuWindowKind.Cocoa, ex.WindowKind);
            }

            // Not the OTHER failure mode. A missing registration is a wiring fault with its own exception type
            // and its own message, and decision V-I4 exists to keep the two tellable apart.
            Assert.IsNotType<GpuBackendProviderMissingException>(ex);
            // And not the Direct3D 11 package's answer either. There is no platform guard here (V-P1), so a
            // PlatformNotSupportedException would mean somebody added one back by analogy.
            Assert.IsNotType<PlatformNotSupportedException>(ex);
        }

        /// <summary>
        /// HEADLESS CREATION IS REAL FROM ROW 4, and this row asserts whichever of the THREE machine states the
        /// machine it is running on is in. A machine with a loader and an ICD creates a device, which reports the
        /// native backend, answers its capability read and disposes cleanly with the shared instance. A machine
        /// with NO LOADER, which is every developer Mac in this fleet, refuses with a message about the MACHINE
        /// rather than about the package: no loader is not an unfinished row, and the old "the device lands in
        /// row 4" refusal must be gone from this path entirely. A machine with a LOADER AND NO DRIVER refuses the
        /// same way and names the driver, which is the state a bare CI image is in.
        /// <para>
        /// THE THIRD STATE IS WHY THIS ROW IS WRITTEN THIS WAY. It was written as a two-way branch, and the plain
        /// <c>ubuntu-latest</c> runner turned out to be in neither half: it has a loader, so the "no loader"
        /// reasoning did not hold, and no ICD, so creation failed with the wrong exception type and a message
        /// claiming a probe had answered yes. CI run 31062315211 is the record. The branch is on the PROBE's own
        /// sentence rather than on the operating system, because the machine is what decides and the runner
        /// images move.
        /// </para>
        /// <para>
        /// THE REAL-DEVICE PATH IS CI-DEFERRED to the <c>vulkan-native</c> Linux leg
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/529), which is the only machine in the net with a
        /// driver. Everything about the device that CAN be asserted without one is asserted device-free in
        /// <see cref="VulkanInstanceLifecycleTests"/>, <see cref="VulkanFeatureChainTests"/>,
        /// <see cref="VulkanDeviceSelectionTests"/> and <see cref="VulkanDeviceLossLatchTests"/>. This row is the
        /// one that will start meaning something the day the leg exists, and it is deliberately not skippable so
        /// it cannot go quiet.
        /// </para>
        /// </summary>
        [Fact]
        public void HeadlessCreation_BuildsARealDevice_OrFailsAboutTheMachine()
        {
            var provider = new VulkanBackendProvider();
            string? missing = TryProbe();

            if (missing is not null)
            {
                // NOT an InvalidOperationException, which is what a creation that skipped the probe raises. That
                // type is reserved for the genuinely surprising case, a machine that answered yes and then failed
                // anyway, and its message says so in as many words.
                var ex = Assert.Throws<VulkanBackendCreationUnsupportedException>(() => provider.CreateHeadless());

                Assert.Equal(VulkanBackendCreationRefusal.MachineUnsupported, ex.Reason);
                Assert.Equal(missing, ex.MissingRequirement);
                Assert.Equal("GpuBackendSelector.IsBackendSupported", ex.Probe);
                Assert.IsAssignableFrom<NotSupportedException>(ex);
                // The row-4 refusal is retired from this path. A message naming 514 here would mean the device
                // row did not actually wire itself in.
                Assert.DoesNotContain("514", ex.Message, StringComparison.Ordinal);

                if (missing.Contains(VulkanSupportProbe.NoDriverInstalled, StringComparison.Ordinal))
                {
                    // MACHINE STATE TWO: a loader with nothing behind it, the ordinary state of a bare CI runner
                    // and of most servers. The refusal has to name the DRIVER rather than the loader, because
                    // the loader is present and telling this reader to install one sends them after a library
                    // they already have. It also has to carry the fix, since "expected on CI" and "broken" are
                    // the same log line otherwise.
                    Assert.Contains(VulkanSupportProbe.NoDriverInstalled, ex.MissingRequirement, StringComparison.Ordinal);
                    Assert.Equal("mesa-vulkan-drivers", ex.DriverPackage);
                }
                else if (missing.Contains(VulkanSupportProbe.NoLoaderResolved, StringComparison.Ordinal))
                {
                    // MACHINE STATE ONE: no libvulkan at all, which is every macOS machine this is written on.
                    Assert.Contains(VulkanSupportProbe.NoLoaderResolved, ex.MissingRequirement, StringComparison.Ordinal);
                }

                // Any OTHER refusal (a pre-1.3 loader, a device under the descriptor limit, a probe that threw)
                // is still a machine refusal and is still pinned by the two assertions above the branch. What is
                // not asserted is its wording, because those states have no machine in the net to read it on.

                // And nothing was claimed on the way out, which is what stops a failed creation holding the
                // process instance alive for the rest of the run. Stronger than it was: the refusal now happens
                // before the lease is taken at all rather than being unwound after it.
                Assert.Equal(0, VulkanInstance.LeaseCount);
                return;
            }

            // MACHINE STATE THREE: a loader and a driver, so a real device.
            GpuProviderDevice created = provider.CreateHeadless();
            try
            {
                Assert.NotNull(created.Device);
                Assert.Equal(GpuBackendKind.VulkanNative, created.Device.Backend);
                Assert.False(string.IsNullOrWhiteSpace(created.Device.Capabilities.DeviceName));
                // A headless device has no swapchain, which is a fact about the path rather than an unbuilt
                // member.
                Assert.Null(created.Device.SwapchainFramebuffer);
                // Nothing is latched on a healthy device, so the header field stays absent.
                Assert.Null(created.Device.Diagnostics.DeviceLossReason);
                Assert.False(created.Device.Diagnostics.IsDeviceLost);
                // There is no Vulkan analogue of the Direct3D 11 driver-threading query, so both halves are null
                // rather than a probe that failed.
                Assert.Null(created.ThreadingCaps);
                Assert.Null(created.ThreadingProbeFailure);

                Assert.True(VulkanInstance.LeaseCount >= 1);
                Assert.True(VulkanInstance.IsLive);

                // Safe after the device is alive and safe again after it is dead, which is the V-F10 contract.
                created.Device.WaitForIdle();
            }
            finally
            {
                created.Device.Dispose();
            }

            // Disposed twice on purpose: a consumer is entitled to, and a second release that dropped the
            // refcount again would destroy an instance a concurrent device is still calling through.
            created.Device.Dispose();
            created.Device.WaitForIdle();
        }

        /// <summary>
        /// The two refusing machine states have to be TELLABLE APART, and no machine in this fleet can show both,
        /// so the discrimination itself is asserted here rather than being left to whichever runner happens to
        /// run the row above. If either sentence ever contained the other, that row's branch would silently take
        /// the wrong arm and assert the wrong contract while staying green, which is a failure mode that a
        /// machine-dependent branch has and a plain one does not.
        /// <para>
        /// The driver sentence also has to carry its FIX. "Expected on a bare CI runner" and "this backend is
        /// broken" are the same log line to a reader who is not told which, and that ambiguity is what cost CI run
        /// 31062315211 its diagnosis time.
        /// </para>
        /// </summary>
        [Fact]
        public void TheTwoRefusingMachineStates_ReadAsThemselves()
        {
            Assert.DoesNotContain(VulkanSupportProbe.NoLoaderResolved, VulkanSupportProbe.NoDriverInstalled,
                StringComparison.Ordinal);
            Assert.DoesNotContain(VulkanSupportProbe.NoDriverInstalled, VulkanSupportProbe.NoLoaderResolved,
                StringComparison.Ordinal);

            // The loader sentence is about a missing LOADER and the driver sentence is about a missing DRIVER, on
            // a machine whose loader is present. Sending a reader after a library they already have is the one
            // wrong turn a merged message would cause.
            Assert.Contains("loader", VulkanSupportProbe.NoLoaderResolved, StringComparison.Ordinal);
            Assert.Contains("driver (ICD)", VulkanSupportProbe.NoDriverInstalled, StringComparison.Ordinal);
            Assert.Contains("mesa-vulkan-drivers", VulkanSupportProbe.NoDriverInstalled, StringComparison.Ordinal);
        }

        /// <summary>
        /// THE LEDGER OF UNBUILT MEMBERS IS EMPTY, and this row is what asserts that it stays empty. It began as
        /// the list of members a later row owned, each throwing a message naming its own row rather than returning
        /// something that failed later somewhere less informative, which is the discipline
        /// <c>D3D11ResourceFactory</c> established between its own row and the ones that filled it in. Row 9
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/519) took the factory and the shared sampler pair off
        /// the list, and row 17 (https://github.com/APKiwiOrg/KhaozEngine/issues/527) took the swapchain pair,
        /// which was the last of them. Asserted through the seam type so the set cannot drift from what
        /// <see cref="IGpuDevice"/> actually declares.
        /// <para>
        /// THE ASSERTION FLIPPED WITH THE LAST ROW RATHER THAN BEING DELETED WITH IT. What it caught while the
        /// ledger still had entries was a member that went on refusing after its row had landed, a device that
        /// never wired itself in, and the same mistake in the other direction is a member that goes BACK to
        /// refusing. So every member the ledger ever carried is EXERCISED here rather than merely read: a row that
        /// only read properties would go quiet exactly where the swapchain pair went wrong.
        /// </para>
        /// <para>
        /// IT RUNS ONLY WHERE A REAL DEVICE EXISTS, which in CI is the Vulkan matrix and sync validation.
        /// A developer Mac has no loader and the Windows runners
        /// have no ICD, so both take the early return below. That is why the stale swapchain assertion this row
        /// used to make was invisible to every local run and red on BOTH Linux legs of every full-tier dispatch
        /// from the 2026-08-09 cron onward (https://github.com/APKiwiOrg/KhaozEngine/issues/622). A row whose only
        /// machine is one leg pair has to say what it asserts THERE, because nothing else will ever tell it.
        /// </para>
        /// </summary>
        [Fact]
        public void TheUnbuiltMemberLedger_IsEmpty()
        {
            // No device to ask on this machine, whichever of the two refusing states it is in, and the row above
            // is the one that asserts the refusal itself.
            if (TryProbe() is not null) return;

            GpuProviderDevice created = new VulkanBackendProvider().CreateHeadless();
            try
            {
                IGpuDevice device = created.Device;

                Assert.NotNull(device.Factory);
                Assert.NotNull(device.PointSampler);
                Assert.NotNull(device.LinearSampler);

                // A null list is an argument error rather than a "not built yet", now that the member is built.
                Assert.Throws<ArgumentNullException>(() => device.Submit(null!));

                // THE SWAPCHAIN PAIR, CALLED FOR REAL rather than asserted about. A headless device has no
                // swapchain, so the resize is the silent no-op the seam asks for and the present is the uniform
                // ring's rotation and the retire drain with nothing to present. The frame boundary is crossed
                // TWICE because once only proves the first segment: the second crossing is the one that reopens a
                // segment the ring has already closed.
                device.ResizeSwapchain(1, 1);
                device.Present();
                device.Present();

                // And it presented nothing on the way through. The framebuffer is null because the headless path
                // enables no surface extension at all (V-N6), and FramesBegun is the SWAPCHAIN's own frame count,
                // so a headless present reporting one would mean a swapchain got built where none was asked for.
                Assert.Null(device.SwapchainFramebuffer);
                Assert.Equal(0L, device.Counters.FramesBegun);
            }
            finally
            {
                created.Device.Dispose();
            }

            // The one refusal the pair still makes is about a DEAD device, which is a lifecycle guard rather than
            // an unbuilt member and carries its own exception type. Worth pinning here because it is the assertion
            // that would have gone missing along with the NotSupportedException pair.
            Assert.Throws<ObjectDisposedException>(() => created.Device.Present());
        }

        // The probe, with the same swallow the provider applies, so a machine whose loader throws out of the
        // P/Invoke layer is a "no" here too rather than a red test. Reaching past the provider is deliberate: the
        // rows above compare the two, and comparing them through the same catch is what makes the comparison mean
        // something on a machine where the probe cannot even ask.
        static string? TryProbe()
        {
            try
            {
                return VulkanSupportProbe.MissingRequirement();
            }
            catch (Exception ex)
            {
                return "the probe threw " + ex.GetType().Name + ", which the provider reports as unsupported";
            }
        }
    }

    /// <summary>
    /// That the test process actually has the REAL native Vulkan provider registered, through
    /// <c>KhaozEngine.TestSupport.Gpu/VulkanBackendRegistration.cs</c>, which this assembly calls from the thin
    /// module initializer in <c>VulkanBackendRegistrationInitializer.cs</c>. Attribute-gated tests register
    /// through <c>GpuTestGate</c>. These rows are exactly why the initializer remains: they carry no
    /// <c>[GpuFact]</c>, so a filtered run of them alone never touches that gate.
    /// <para>
    /// In the non-parallel collection because it reads the process-wide registry, which BOTH append audits
    /// temporarily empty, this backend's own included. Worth asserting at all because the registration is
    /// invisible: no GPU test runs on this backend yet, so nothing else in the suite fails if it silently stops
    /// happening.
    /// </para>
    /// </summary>
    [Collection("GraphicsBackendGlobalState")]
    public sealed class VulkanBackendRegistrationTests
    {
        /// <summary>A test process runs the C++ provider unless the variable asks for the control.</summary>
        [Fact]
        public void TheTestAssembly_RegistersTheCppProvider_UnlessTheControlIsAskedFor()
        {
            bool control = Environment.GetEnvironmentVariable("KE_VULKAN_TEST_PROVIDER") == "control";

            Assert.IsType(control ? typeof(VulkanBackendProvider) : typeof(CppVulkanProvider),
                GpuBackendProviders.Require(GpuBackendKind.VulkanNative));
        }

        /// <summary>A repeated startup call seats the same C++ provider.</summary>
        [Fact]
        public void Register_SeatsOneCppProvider_HoweverOftenItIsCalled()
        {
            using var scope = new BackendProviderScope(GpuBackendKind.VulkanNative, provider: null);
            KhaozEngineVulkan.Register();
            IGpuBackendProvider first = GpuBackendProviders.Require(GpuBackendKind.VulkanNative);
            Assert.IsType<CppVulkanProvider>(first);

            KhaozEngineVulkan.Register();
            KhaozEngineVulkan.Register();

            Assert.Same(first, GpuBackendProviders.Require(GpuBackendKind.VulkanNative));
        }

        [Fact]
        public void CreateControl_ReturnsTheManagedProvider_AndRegistersNothing()
        {
            using var scope = new BackendProviderScope(GpuBackendKind.VulkanNative, provider: null);

            Assert.IsType<VulkanBackendProvider>(KhaozEngineVulkan.CreateControl());

            Assert.False(GpuBackendProviders.IsRegistered(GpuBackendKind.VulkanNative));
        }

        // The fourteenth append site, RequiresProvider answering provider-backed with no edit at all, is asserted
        // once in GpuBackendKindVulkanAppendAuditTests where the audit narrative reads it. It was duplicated
        // verbatim here, which is a row that can only ever go red in two places at once.

        /// <summary>
        /// The registration is what makes the machine question askable at all, so the selector must route the
        /// native kind to THIS provider's functional probe rather than to Veldrid, which cannot answer for a
        /// backend it does not implement. Compared against the provider's own answer rather than pinned to a
        /// constant, because the right answer is a fact about the machine the suite is running on.
        /// </summary>
        [Fact]
        public void IsBackendSupported_RoutesToTheVulkanProvidersOwnProbe()
        {
            IGpuBackendProvider provider = GpuBackendProviders.Require(GpuBackendKind.VulkanNative);

            Assert.Equal(provider.IsSupported(),
                GpuBackendSelector.IsBackendSupported(GpuBackendKind.VulkanNative));
        }
    }
}
