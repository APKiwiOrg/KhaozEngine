using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Entry and preset flips retire replaced temporal targets and settle at a stable device footprint.</summary>
    public sealed class TemporalEntryFlipMemoryGpuTests(ITestOutputHelper output) : TemporalResolveGpuFacts
    {
        const int W = 3456, H = 2234, Cycles = 4, FramesPerStep = 2;

        // One cycle, anti-aliasing off last (a null entry), so the next cycle rebuilds the temporal targets as well.
        static readonly (TemporalUpscale Preset, TemporalResolveEntry? Entry)[] Steps =
        [
            (TemporalUpscale.Native, TemporalResolveEntry.Fused),
            (TemporalUpscale.Native, TemporalResolveEntry.Split),
            (TemporalUpscale.Quality, TemporalResolveEntry.Split),
            (TemporalUpscale.Quality, TemporalResolveEntry.Fused),
            (TemporalUpscale.Performance, TemporalResolveEntry.Split),
            (TemporalUpscale.Native, null),
        ];

        [GpuFact]
        public void FlippingTheEntryAndThePresetKeepsDeviceMemoryFlat()
        {
            var stage = new FrontStage(W, H, 4.5f);
            using var fx = new TemporalFixture(W, H, s => stage.Setup(s, AntiAliasing.Temporal));
            Scene3D scene = fx.Scene;
            var vulkan = fx.Device as VulkanGpuDevice;
            output.WriteLine($"{fx.Device.Backend} on {fx.Device.Capabilities.DeviceName}, {W}x{H}, {Cycles} cycles of "
                + $"{Steps.Length} steps, {FramesPerStep} frames a step");

            var readings = new List<MemoryReading>();
            for (int c = 0; c < Cycles; c++)
            {
                foreach ((TemporalUpscale preset, TemporalResolveEntry? entry) in Steps)
                {
                    scene.Post.Quality.AntiAliasing = entry is null ? AntiAliasing.Off : AntiAliasing.Temporal;
                    scene.Post.Temporal.Upscale = preset;
                    scene.TemporalResolveEntryForTests = entry;
                    if (entry is null && vulkan is not null)
                        FinishOffTransition(fx, stage, vulkan);
                    else
                        fx.Frames(FramesPerStep, Draw(stage));
                    Assert.Equal(entry is not null, scene.ResolvedLastRenderForTests);
                    var renderer = scene.TemporalResolveRendererForTests
                        ?? throw new InvalidOperationException("the resolve never ran");
                    // Only a frame that records the split holds its targets.
                    Assert.Equal(entry == TemporalResolveEntry.Split, renderer.SplitTargetsAllocated);
                    Assert.Equal(entry is not null, renderer.VisibilityHistory.Allocated);
                    if (entry is not null)
                    {
                        var visibility = renderer.VisibilityHistory.Texture(scene.TemporalHistory.WriteIndex);
                        Assert.Equal(KhaozEngine.Gpu.GpuPixelFormat.R8UNorm, visibility.Format);
                        Assert.Equal(((uint)scene.RenderTargetWidth, (uint)scene.RenderTargetHeight),
                            (visibility.Width, visibility.Height));
                    }
                    if (entry is { } e) Assert.Equal(e, renderer.LastEntry);
                }
                if (vulkan is null) continue;

                Assert.Equal(0, scene.TemporalEntryPendingRetirementsForTests);
                Assert.Equal(0, vulkan.Retired.Count);
                MemoryReading settled = ReadMemory(vulkan);
                output.WriteLine($"cycle {c + 1}, settled {settled}");
                readings.Add(settled);
            }
            scene.TemporalResolveEntryForTests = null;

            if (vulkan is null) return;

            Assert.NotEmpty(readings);
            foreach (MemoryReading reading in readings.Skip(1))
            {
                Assert.Equal(readings[0].TextureBytes, reading.TextureBytes);
                Assert.Equal(readings[0].BufferBytes, reading.BufferBytes);
                Assert.Equal(readings[0].Resources, reading.Resources);
                Assert.True(reading.NativeAllocations <= readings[0].NativeAllocations);
                Assert.True(reading.CommittedBytes <= readings[0].CommittedBytes);
            }
        }

        void FinishOffTransition(TemporalFixture fixture, FrontStage stage, VulkanGpuDevice device)
        {
            Scene3D scene = fixture.Scene;
            var history = scene.TemporalHistory;
            var visibility = scene.TemporalResolveRendererForTests!.VisibilityHistory;
            var post = scene.TemporalPostTargetsForTests!;
            (string Name, IGpuTexture? Texture)[] targets =
            [
                ("history color 0", history.Color(0)), ("history color 1", history.Color(1)),
                ("confidence 0", history.Confidence(0)), ("confidence 1", history.Confidence(1)),
                ("previous depth 0", history.PreviousDepth(0)), ("previous depth 1", history.PreviousDepth(1)),
                ("visibility 0", visibility.Texture(0)), ("visibility 1", visibility.Texture(1)),
                ("post ping A", post.PingA), ("post ping B", post.PingB), ("opaque color", post.OpaqueColor),
                ("bloom A", post.BloomA), ("bloom B", post.BloomB),
            ];
            var replaced = targets.Where(target => target.Texture is not null)
                .Select(target => (target.Name, Texture: (VulkanTexture)target.Texture!)).ToArray();
            fixture.Frames(1, Draw(stage));

            Assert.False(history.TargetsAllocated);
            Assert.True(scene.TemporalEntryPendingRetirementsForTests >= replaced.Length);
            MemoryReading held = ReadMemory(device);
            string backing = string.Join(", ", replaced.Select(target =>
                $"{target.Name} {target.Texture.Format} {target.Texture.Width}x{target.Texture.Height} "
                + $"backing 0x{target.Texture.Allocation.Chunk!.Memory:x} {target.Texture.Allocation.Chunk!.Size} bytes"
                + (target.Texture.Allocation.Chunk!.IsDedicated ? " dedicated" : " pooled")));

            // The second boundary seals the batch. The frame's idle wait completes its fence before the third polls it.
            fixture.Frames(1, Draw(stage));
            MemoryReading originalSample = ReadMemory(device);
            int pendingAtOriginalSample = scene.TemporalEntryPendingRetirementsForTests;
            string stillOwned = string.Join(", ", replaced.Where(target => !target.Texture.IsDisposed)
                .Select(target => target.Name));
            fixture.Frames(1, Draw(stage));

            MemoryReading released = ReadMemory(device);
            Assert.All(replaced, target => Assert.True(target.Texture.IsDisposed));
            Assert.All(replaced.Select(target => target.Texture.Allocation.Chunk!).Where(chunk => chunk.IsDedicated),
                chunk => Assert.True(chunk.IsDestroyed));
            Assert.True(released.TextureBytes < held.TextureBytes);
            output.WriteLine($"off transition replaced {backing}");
            output.WriteLine($"held {held}, original sample {originalSample} with {pendingAtOriginalSample} "
                + $"pending scene objects ({stillOwned}), released {released}");
        }

        static MemoryReading ReadMemory(VulkanGpuDevice device)
        {
            var snapshot = device.ReadMemorySnapshot();
            return new(device.Memory.LiveDeviceAllocations, Count(snapshot.CommittedBytes),
                Count(snapshot.LogicalTextureBytes), Count(snapshot.LogicalBufferBytes), Count(snapshot.LiveResourceCount));
        }

        static ulong Count(GpuDiagnosticMetric metric) => Assert.IsType<ulong>(metric.Value?.UInt64);

        readonly record struct MemoryReading(long NativeAllocations, ulong CommittedBytes,
            ulong TextureBytes, ulong BufferBytes, ulong Resources);

        [GpuFact]
        public void EntryFlipKeepsVisibilityBytesExact()
        {
            using var rig = new Rig();
            using GpuRetireQueue retired = GpuRetireQueue.Create(rig.Device);
            using IGpuTexture signal = rig.Device.Factory.CreateTexture(
                GpuTextureDescription.Texture2D(N, N, GpuPixelFormat.R8UNorm, GpuTextureUsage.Sampled));
            output.WriteLine($"{rig.Device.Backend} on {rig.Device.Capabilities.DeviceName}");
            (TemporalResolveEntry Entry, int Display)[] steps =
            [
                (TemporalResolveEntry.Fused, 8), (TemporalResolveEntry.Split, 8),
                (TemporalResolveEntry.Split, 12), (TemporalResolveEntry.Fused, 12),
                (TemporalResolveEntry.Split, 16), (TemporalResolveEntry.Fused, 16),
            ];
            byte[] previous = [];
            Vector2 previousJitter = default;
            int frame = 0;
            foreach ((TemporalResolveEntry entry, int display) in steps)
            {
                bool resized = rig.ResizeDisplay(display, display);
                for (int repeat = 0; repeat < 2; repeat++, frame++)
                {
                    rig.Renderer.SelectEntry(entry, retired);
                    bool ready = !resized && frame > 0;
                    if (resized) previousJitter = default;
                    byte[] bytes = Enumerable.Range(0, N * N).Select(i => (byte)(i * 3 + frame * 29)).ToArray();
                    rig.Device.UpdateTexture(signal, bytes, 0, 0, N, N);
                    float[] current = Grey((x, _) => Ramp(x));
                    rig.Fill(current, current, Motion((_, _) => Vector2.Zero));
                    rig.BeginFrame();
                    Vector2 jitter = new(0.03125f * frame, -0.015625f * frame);
                    var uniforms = TemporalResolveMath.BuildUniforms(Still, Still, jitter, N, N, display, display, ready);
                    rig.Resolve(uniforms, signal);
                    var visibility = rig.Renderer.VisibilityHistory;
                    var expectedJitter = new Vector4(previousJitter, ready ? 1f : 0f, 0f);
                    Assert.Equal(expectedJitter, rig.Renderer.LastVisibilityUniforms.PreviousJitter);
                    Assert.Equal(bytes, TemporalVisibilityHistoryGpuTests.Read(rig.Device, visibility.Texture(rig.History.WriteIndex)));
                    if (ready)
                        Assert.Equal(previous, TemporalVisibilityHistoryGpuTests.Read(rig.Device, visibility.Texture(rig.History.ReadIndex)));
                    // Re-record the same frame through the other entry. Its copy and previous jitter stay frozen.
                    rig.Renderer.SelectEntry(entry == TemporalResolveEntry.Fused ? TemporalResolveEntry.Split : TemporalResolveEntry.Fused, retired);
                    rig.Device.UpdateTexture(signal, new byte[N * N], 0, 0, N, N);
                    rig.Resolve(uniforms, signal);
                    Assert.Equal(expectedJitter, rig.Renderer.LastVisibilityUniforms.PreviousJitter);
                    Assert.Equal(bytes, TemporalVisibilityHistoryGpuTests.Read(rig.Device, visibility.Texture(rig.History.WriteIndex)));
                    if (ready)
                        Assert.Equal(previous, TemporalVisibilityHistoryGpuTests.Read(rig.Device, visibility.Texture(rig.History.ReadIndex)));
                    rig.History.MarkValidAfterFrame();
                    previous = bytes;
                    previousJitter = jitter;
                    resized = false;
                }
            }
            output.WriteLine($"  {frame} resolving frames and {frame} repeated renders preserve exact R8 bytes and jitter");
        }

        static readonly Color BoxTint = new(0.8f, 0.6f, 0.4f, 1f);

        // The flat wall and four keyed boxes drifting right, enough motion for every resolve path to run.
        static Action<Scene3D, int> Draw(FrontStage stage) => (s, n) =>
        {
            stage.Wall(s);
            for (int i = 0; i < 4; i++)
                s.Draw(new RigidInstanceDraw(stage.Box,
                    Matrix4x4.CreateTranslation(-1f + 0.5f * i + 0.01f * n, 0.3f * (i % 2), 0f))
                { Tint = BoxTint, Motion = MotionKey.From((ulong)(100 + i)) });
        };
    }
}
