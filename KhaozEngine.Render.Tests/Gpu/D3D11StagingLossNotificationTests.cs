using System.Collections.Generic;
using System.Threading;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class D3D11StagingLossNotificationTests
{
    [Theory]
    [Trait("Issue", "2027")]
    [InlineData("texture map", false)]
    [InlineData("buffer map", false)]
    [InlineData("texture upload", false)]
    [InlineData("texture upload", true)]
    public void FirstLossNotifiesAfterReleasingTheContext(string operation, bool reasonThrows)
    {
        var context = new object();
        var liveness = new DeviceLiveness();
        var sink = new ContextCheckingSink(context, liveness);
        var options = new LoggerOptions { Synchronous = true, Sinks = { sink } };
        using var manager = new LogManager(options);
        var reason = new RemovedReason(context, reasonThrows);
        var loss = new D3D11DeviceLossLatch(liveness, reason, manager.GetLogger<D3D11DeviceLossLatch>());
        using var memory = new FakeD3D11StagingMemory { MapResult = D3D11DeviceLossCodes.DeviceRemoved };
        using var texture = new FakeStagingTexture();
        using var buffer = new FakeStagingBuffer();
        var staging = new D3D11StagingAccess(memory, context, loss);

        var refusal = Assert.Throws<D3D11MapResultException>(() =>
        {
            switch (operation)
            {
                case "texture map": _ = staging.Map(texture, GpuMapMode.Read); break;
                case "buffer map": _ = staging.Map(buffer, GpuMapMode.Read); break;
                default: staging.UpdateTexture(texture, [1, 3, 7, 15], 0, 0, 1, 1, 0, 0); break;
            }
        });

        Assert.Equal(D3D11MapResultRefusal.MapFailed, refusal.Reason);
        Assert.Equal(D3D11DeviceLossCodes.DeviceRemoved, refusal.HResult);
        Assert.Equal("DXGI_ERROR_DEVICE_REMOVED", refusal.ResultToken);
        Assert.Equal(D3D11StagingMaps.MapSite, refusal.Site);
        Assert.True(refusal.DeviceLost);
        Assert.True(reason.CapturedUnderContextLock);
        Assert.Equal(refusal.Site, loss.Site);
        Assert.Equal(refusal.HResult, loss.ObservedHresult);
        Assert.Equal(reasonThrows ? D3D11DeviceLossCodes.Ok : D3D11DeviceLossCodes.DeviceHung, loss.RemovedReason);
        Assert.False(staging.Maps.IsMapped(texture));
        Assert.False(staging.Maps.IsMapped(buffer));
        Assert.Contains(LogLevel.Error, sink.Levels);
        if (reasonThrows) Assert.Contains(LogLevel.Warn, sink.Levels);
        Assert.False(sink.HeldContextLock);
        Assert.True(sink.DeviceWasDeadAtDelivery);
    }

    sealed class RemovedReason(object context, bool throws) : ID3D11RemovedReason
    {
        internal bool CapturedUnderContextLock { get; private set; }

        public int GetDeviceRemovedReason()
        {
            CapturedUnderContextLock = Monitor.IsEntered(context);
            if (throws) throw new System.InvalidOperationException("Removal reason unavailable.");
            return D3D11DeviceLossCodes.DeviceHung;
        }
    }

    sealed class ContextCheckingSink(object context, DeviceLiveness liveness) : ILogSink
    {
        internal List<LogLevel> Levels { get; } = [];
        internal bool HeldContextLock { get; private set; }
        internal bool DeviceWasDeadAtDelivery { get; private set; } = true;

        public void Emit(in LogEntry entry)
        {
            Levels.Add(entry.Level);
            HeldContextLock |= Monitor.IsEntered(context);
            DeviceWasDeadAtDelivery &= liveness.IsDead;
        }

        public void Flush() { }
        public void Dispose() { }
    }
}
