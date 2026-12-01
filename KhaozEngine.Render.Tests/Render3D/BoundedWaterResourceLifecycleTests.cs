using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class BoundedWaterResourceLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DomainSetRefusalKeepsThePreviousTransformGenerationUntilRetry(bool warm)
    {
        using var device = new FakeGpuDevice();
        using var targets = new RenderResources(device, 96, 64, false);
        using var retired = GpuRetireQueue.CreateFrameCounted(device, 2);
        using var renderer = new WaterRenderer(device, targets.ColorDepthFB.Outputs, retired);
        using var vertices = device.Factory.CreateBuffer(new(ModelVertex.SizeInBytes * 3, GpuBufferUsage.VertexBuffer));
        using var indices = device.Factory.CreateBuffer(new(6, GpuBufferUsage.IndexBuffer));
        using var commands = new RecordingGpuCommandList(new NullGpuCommandList()) { CaptureBindings = true };
        var factory = (FakeGpuResourceFactory)device.Factory;
        var settings = new WaterSettings { SwellAmplitude = 0, WaveSource = WaterWaveSource.Procedural };
        var look = new WaterLook { SwellAmplitude = 0 };
        byte[] domain = WaterSurfaceDomain.Encode([new(0, 0), new(2, 0), new(0, 2)]);
        var draws = new BoundedWaterDraw[warm ? 5 : 2];
        for (int i = 0; i < draws.Length; i++)
        {
            var mesh = new MeshHandle(i + 1);
            renderer.RegisterBoundedDomain(mesh, domain);
            draws[i] = new(new(mesh, default, Matrix4x4.Identity, look), vertices, indices, 3, GpuIndexFormat.UInt16, 0);
        }

        var previous = warm ? Draw(draws[..2]) : Array.Empty<FakeResourceSet>();
        var refusal = new InvalidOperationException();
        FakeBuffer? rejected = null;
        var refusedDomain = renderer.DomainBufferIdentityForTests(draws[1].Surface.Mesh);
        factory.ResourceSetCreationFailure = description =>
        {
            if (description.Resources is [GpuBufferRange { Buffer: FakeBuffer buffer }, FakeBuffer domainBuffer]
                && ReferenceEquals(refusedDomain, TestObservationIdentity.For(domainBuffer)))
            {
                rejected = buffer;
                return refusal;
            }
            return null;
        };
        Assert.Same(refusal, Assert.Throws<InvalidOperationException>(() => Draw(draws)));
        Assert.Empty(commands.Bindings);
        Assert.True(Assert.IsType<FakeBuffer>(rejected).Disposed);
        Assert.All(factory.ResourceSets.Where(s => s.Resources is [GpuBufferRange r, FakeBuffer]
            && ReferenceEquals(r.Buffer, rejected)), set => Assert.True(set.Disposed));

        factory.ResourceSetCreationFailure = null;
        retired.BeginFrame();
        retired.BeginFrame();
        foreach (var old in previous)
        {
            Assert.False(old.Disposed);
            Assert.False(BufferOf(old).Disposed);
        }
        if (warm)
            Assert.Equal(previous, Draw(draws[..2]));

        var current = Draw(draws);
        Assert.All(current, set =>
        {
            Assert.False(set.Disposed);
            Assert.Same(BufferOf(current[0]), BufferOf(set));
        });
        foreach (var old in previous)
        {
            Assert.DoesNotContain(old, current);
            Assert.False(old.Disposed);
            Assert.False(BufferOf(old).Disposed);
        }
        retired.BeginFrame();
        retired.BeginFrame();
        foreach (var old in previous)
        {
            Assert.True(old.Disposed);
            Assert.True(BufferOf(old).Disposed);
        }

        FakeResourceSet[] Draw(BoundedWaterDraw[] queued)
        {
            commands.Clear();
            var demand = WaterRenderer.LegacyPlanesWithBoundedDemand([], queued.Select(d => d.Surface).ToArray());
            renderer.PrepareFrame(new FramePrepare(settings, demand, 0));
            renderer.Draw(commands, targets, [], WaterTestFrames.TopDown, WaterTestFrames.TopDown,
                -Vector3.UnitY, Color.White, Vector3.UnitY * 100, settings, new SkySettings(), 0, bounded: queued);
            Assert.Equal(queued.Length, commands.Bindings.Count);
            return commands.Bindings.Select(draw => Assert.IsType<FakeResourceSet>(draw.Sets[1].Set)).ToArray();
        }

        static FakeBuffer BufferOf(FakeResourceSet set) =>
            Assert.IsType<FakeBuffer>(Assert.IsType<GpuBufferRange>(set.Resources[0]).Buffer);
    }
}
