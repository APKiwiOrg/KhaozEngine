using System;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class D3D11StagingUploadConcurrencyTests
{
    [Theory]
    [Trait("Issue", "2027")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StagingUploadAndContendingCallsOwnTheSameContext(bool submitCopy)
    {
        var context = new object();
        using var memory = new FakeD3D11StagingMemory();
        using var texture = new FakeStagingTexture(width: 8, height: 8, mipLevels: 2);
        using var copyTarget = new FakeStagingTexture(width: 8, height: 8, mipLevels: 2);
        using var list = D3D11CommandDrivers.CreateDeferred();
        list.Begin();
        list.CopyTexture(texture, copyTarget);
        list.End();

        bool? uploadMapHeldContext = null;
        bool? uploadUnmapHeldContext = null;
        bool? contenderHeldContext = null;
        memory.BeforeTextureMap = mode =>
        {
            if (mode == GpuMapMode.Write) uploadMapHeldContext = Monitor.IsEntered(context);
            else contenderHeldContext = Monitor.IsEntered(context);
        };
        memory.BeforeTextureUnmap = subresource =>
        {
            if (subresource == 1) uploadUnmapHeldContext = Monitor.IsEntered(context);
        };

        var staging = new D3D11StagingAccess(memory, context);
        using var pause = new UploadPause(memory, context);
        byte[] pixels = [1, 3, 7, 15];
        var upload = Task.Run(() => staging.UpdateTexture(texture, pixels, 0, 0, 1, 1, mipLevel: 1, arrayLayer: 0));
        var contenderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Exception?> contender = Task.FromResult<Exception?>(null);
        try
        {
            await Task.WhenAny(pause.Reached, upload);
            Assert.True(pause.Reached.IsCompleted);
            contender = Task.Run<Exception?>(() =>
            {
                contenderStarted.SetResult();
                return Record.Exception(() =>
                {
                    if (submitCopy)
                    {
                        var emitter = new D3D11RecordingDriverTests.CapturingEmitter(new D3D11EmitterCallLog(),
                            (source, _) =>
                            {
                                contenderHeldContext = Monitor.IsEntered(context);
                                Assert.Same(texture, source);
                                Assert.False(memory.IsMapped(texture.MapTarget));
                                Assert.Equal(pixels, memory.Bytes.AsSpan(0, pixels.Length).ToArray());
                            });
                        D3D11CommandDrivers.Submit(context, list, ref emitter);
                    }
                    else
                    {
                        _ = staging.Map(texture, GpuMapMode.Read);
                        staging.Unmap(texture);
                    }
                });
            });
            await Task.WhenAny(contenderStarted.Task, contender);
        }
        finally
        {
            pause.Release();
            await Task.WhenAll(upload, contender);
        }

        Assert.True(uploadMapHeldContext);
        Assert.True(pause.HeldContextAtRowCopy);
        Assert.True(uploadUnmapHeldContext);
        Assert.Null(await contender);
        Assert.True(contenderHeldContext);
    }

    [Fact]
    [Trait("Issue", "2027")]
    public void PublicUnmapCannotConsumeTheUploadsNonBaseMap()
    {
        using var memory = new FakeD3D11StagingMemory();
        using var texture = new FakeStagingTexture(width: 8, height: 8, mipLevels: 2);
        var staging = new D3D11StagingAccess(memory, new object());
        memory.BeforeTextureRowsWritten = () =>
        {
            var refusal = Assert.Throws<GpuStagingMapStateException>(() => staging.Unmap(texture));
            Assert.Equal(GpuStagingMapRefusal.NotMapped, refusal.Reason);
            Assert.Equal(GpuBackendKind.Direct3D11Native, refusal.Backend);
            Assert.Null(memory.LastTextureUnmap);
            Assert.True(memory.IsMapped(texture.MapTarget));
        };

        staging.UpdateTexture(texture, [1, 3, 7, 15], 0, 0, 1, 1, mipLevel: 1, arrayLayer: 1);

        Assert.Equal(3, memory.LastTextureUnmap);
        Assert.False(memory.IsMapped(texture.MapTarget));
    }

    sealed class UploadPause : IDisposable
    {
        readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly ManualResetEventSlim _release = new();
        readonly object _context;

        internal UploadPause(FakeD3D11StagingMemory memory, object context)
        {
            _context = context;
            memory.BeforeTextureRowsWritten = Wait;
        }

        internal Task Reached => _reached.Task;
        internal bool? HeldContextAtRowCopy { get; private set; }
        internal void Release() => _release.Set();

        void Wait()
        {
            HeldContextAtRowCopy = Monitor.IsEntered(_context);
            _reached.SetResult();
            _release.Wait();
        }

        public void Dispose() => _release.Dispose();
    }
}
