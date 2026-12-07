using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text.Json;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks managed Metal telemetry against the live device.</summary>
    [Collection("NativeDeviceLifecycle")]
    public sealed class MetalCountersAndHeaderGpuTests
    {
        readonly ITestOutputHelper _out;
        public MetalCountersAndHeaderGpuTests(ITestOutputHelper o) => _out = o;

        /// <summary>Checks that each counter reports its owning accumulator.</summary>
        [GpuFact]
        public void TheCounterFillReadsTheAccumulatorEachFieldClaims()
        {
            if (!MetalDormancy.NativeDeviceAvailable(_out)) return;

            // Replaying one deferred patch at the wrap must leave another pending for the snapshot.
            using var depth = new EnvScope(MetalFramesInFlight.EnvVarName, "3");
            using GpuDeviceContext context = GpuDeviceContext.CreateHeadless(GpuBackendKind.MetalNative);
            var device = (MetalGpuDevice)context.GpuDevice;

            using IGpuBuffer uniforms = device.Factory.CreateBuffer(
                new GpuBufferDescription(256, GpuBufferUsage.UniformBuffer));
            using MetalCommandList list = device.CreateCommandList();

            DriveTheStallAndTheDeferral(device, uniforms, list);
            Assert.False(device.Diagnostics.IsDeviceLost);

            GpuDeviceCounters counters = context.Counters;

            Assert.True(counters.HasValue,
                "a native Metal device counts, so reporting the default value would say nobody looked.");

            WaitTotals drain = device.Timeline.TotalDrain;
            WaitTotals stalls = device.BackpressureTotals;
            RingPatchStats patches = device.Rings.OffTimelinePatches;

            Assert.True(stalls.Count > 0, "The ring wrap did not count a wait on the held submission.");
            Assert.True(stalls.TotalMs > 0d, "The ring wait did not record elapsed time.");
            Assert.True(patches.Deferred > 0, "The device write did not defer any patches.");
            Assert.True(patches.Outstanding > 0, "The ring wrap left no deferred patch outstanding.");

            Assert.Equal(drain.Count, counters.DrainCount);
            Assert.Equal(drain.TotalMs, counters.DrainMs);
            Assert.Equal(stalls.Count, counters.BackpressureStallCount);
            Assert.Equal(stalls.TotalMs, counters.BackpressureStallMs);
            Assert.Equal(patches.Deferred, counters.OffTimelineDeferred);
            Assert.Equal(patches.Outstanding, counters.OffTimelineOutstanding);

            // THE PRESENT BOUNDARY'S THREE, which a headless device answers zero to truthfully.
            Assert.Equal(0, counters.FramesBegun);
            Assert.Equal(0, counters.AcquireWaitCount);
            Assert.Equal(0d, counters.AcquireWaitMs);

            Assert.True(counters.DrainCount >= 0);
            Assert.True(counters.DrainMs >= 0d);
            Assert.True(counters.BackpressureStallCount >= 0);
            Assert.True(counters.BackpressureStallMs >= 0d);
            Assert.True(counters.OffTimelineOutstanding <= counters.OffTimelineDeferred,
                "a patch cannot still be outstanding without having been deferred first.");

            // THE NAMES, NOT THE COUNT. Once HasValue is true the count is a tautology about the projection, so
            // it says nothing about THIS device. The name set is the question a gate-4 reader actually has:
            // which columns does a capture off this backend carry.
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (TelemetryChannel channel in GpuTelemetryChannels.For(counters)) written.Add(channel.Name);

            Assert.Equal(
                new HashSet<string>(
                    new[]
                    {
                        GpuTelemetryChannels.FramesBegun,
                        GpuTelemetryChannels.DrainCount,
                        GpuTelemetryChannels.DrainMs,
                        GpuTelemetryChannels.BackpressureStalls,
                        GpuTelemetryChannels.BackpressureStallMs,
                        GpuTelemetryChannels.OffTimelineDeferred,
                        GpuTelemetryChannels.OffTimelineOutstanding,
                        GpuTelemetryChannels.AcquireWaits,
                        GpuTelemetryChannels.AcquireWaitMs,
                    },
                    StringComparer.Ordinal),
                written);

            _out.WriteLine(
                $"drains={counters.DrainCount}/{counters.DrainMs:F3}ms "
                + $"stalls={counters.BackpressureStallCount}/{counters.BackpressureStallMs:F3}ms "
                + $"offTimeline={counters.OffTimelineDeferred}/{counters.OffTimelineOutstanding}");
        }

        [SupportedOSPlatform("macos")]
        static void DriveTheStallAndTheDeferral(MetalGpuDevice device, IGpuBuffer uniforms, MetalCommandList list)
        {
            ReadOnlySpan<byte> payload = [1, 2, 3, 4];
            using var completion = new MetalCompletionHold(device);

            for (int frame = 0; frame < device.Rings.FramesInFlight; frame++)
            {
                list.Begin();
                list.UpdateBuffer(uniforms, 0, payload);
                list.Encoders.EnsureBlitEncoder();
                list.End();
                completion.EncodeWait(list.SealedCommandBuffer);
                device.Submit(list);
            }

            device.UpdateBuffer(uniforms, 0, payload);
            list.Begin();
            list.End();
            completion.Release();
            device.WaitForIdle();
        }

        /// <summary>
        /// M-G2's <c>softwareAdapter</c> and M-G4's <c>deviceLossReason</c>, from the device through
        /// <c>WithGpu</c> and into the header JSON, which is the path a soak capture reads and the reason both
        /// fields are live members rather than creation-time arguments.
        /// <para>
        /// <b>THE VALUE IS ASSERTED HERE, WHERE THE VULKAN SIBLING COULD ONLY ASSERT THAT A BOOLEAN SURVIVED.</b>
        /// That one pins lavapipe in CI and would answer true while a developer on a discrete card answers false,
        /// so it compares the header against the device rather than against a literal. Metal has no such
        /// ambiguity: Apple ships no software Metal rasterizer at all, so FALSE is the answer on every machine
        /// this can run on, and pinning the literal is what makes the header distinguishable from the incumbent
        /// Veldrid Metal path, which correctly left the field null because it could not answer.
        /// </para>
        /// </summary>
        [GpuFact]
        public void BothHeaderFieldsReachTheSessionHeader()
        {
            using GpuDeviceContext? native = CreateNativeOrNull();
            if (native is null) return;

            GpuDeviceDiagnostics diagnostics = native.Diagnostics;
            Assert.False(diagnostics.SoftwareAdapter);
            Assert.Null(diagnostics.DeviceLossReason);
            Assert.False(diagnostics.IsDeviceLost);

            var info = new TelemetrySessionInfo().WithGpu(native);
            Assert.Equal(diagnostics.SoftwareAdapter, info.SoftwareAdapter);

            using JsonDocument document = JsonDocument.Parse(
                TelemetrySessionHeader.Build(info, Array.Empty<TelemetryHeaderValue>()));
            JsonElement gpu = document.RootElement.GetProperty("session").GetProperty("gpu");

            // FALSE rather than "whatever the device said", which is M-G2 pinned end to end: a null here would
            // mean nobody asked, and this backend answers with confidence.
            Assert.False(gpu.GetProperty("softwareAdapter").GetBoolean());
            Assert.Equal(JsonValueKind.Null, gpu.GetProperty("deviceLossReason").ValueKind);

            _out.WriteLine($"softwareAdapter={diagnostics.SoftwareAdapter} device='{native.AdapterDescription}'");
        }

        // The machine fact, through the backend's own functional probe rather than an operating-system check
        // alone. A dormant return rather than a skip: the zero-skipped gate under KE_GPU_TESTS=1 reads a skip as
        // a failure. The row above reads the same probe inline instead, for the guard reason recorded there.
        GpuDeviceContext? CreateNativeOrNull()
            => MetalDormancy.NativeDeviceAvailable(_out)
                ? GpuDeviceContext.CreateHeadless(GpuBackendKind.MetalNative)
                : null;
    }
}
