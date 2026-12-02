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
    [InlineData(true)]
    [InlineData(false)]
    public async Task StagingUploadKeepsTheContextThroughTheRowCopy(bool submitCopy)
    {
        var context = new object();
        using var memory = new FakeD3D11StagingMemory();
        using var texture = new FakeStagingTexture();
        using var copyTarget = new FakeStagingTexture();
        using var list = D3D11CommandDrivers.CreateDeferred();
        list.Begin();
        list.CopyTexture(texture, copyTarget);
        list.End();

        var staging = new D3D11StagingAccess(memory, context);
        using var pause = new UploadPause(memory);
        byte[] pixels = [1, 3, 7, 15];
        var upload = Task.Run(() => staging.UpdateTexture(texture, pixels, 0, 0, 1, 1, 0, 0));
        await Task.WhenAny(pause.Reached, upload);
        if (upload.IsCompleted) await upload;
        Assert.True(pause.Reached.IsCompleted);

        var contextAvailable = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var contender = Task.Run(() =>
        {
            bool entered = Monitor.TryEnter(context);
            if (entered) Monitor.Exit(context);
            contextAvailable.SetResult(entered);
            return Record.Exception(() =>
            {
                if (submitCopy)
                {
                    var emitter = new D3D11CountingEmitter(new D3D11EmitterCallLog());
                    D3D11CommandDrivers.Submit(context, list, ref emitter,
                        new CopyCompletion(memory, texture.MapTarget, pixels));
                }
                else
                {
                    _ = staging.Map(texture, GpuMapMode.Read);
                    try
                    {
                        Assert.Equal(pixels, memory.Bytes.AsSpan(0, pixels.Length).ToArray());
                    }
                    finally
                    {
                        staging.Unmap(texture);
                    }
                }
            });
        });

        bool uploadReleasedContext = await contextAvailable.Task;
        pause.Release();
        await upload;
        Exception? contenderError = await contender;
        Assert.False(uploadReleasedContext);
        Assert.Null(contenderError);
    }

    [Fact]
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

        internal UploadPause(FakeD3D11StagingMemory memory) => memory.BeforeTextureRowsWritten = Wait;
        internal Task Reached => _reached.Task;
        internal void Release() => _release.Set();

        void Wait()
        {
            _reached.SetResult();
            _release.Wait();
        }

        public void Dispose() => _release.Dispose();
    }

    sealed class CopyCompletion(FakeD3D11StagingMemory memory, object texture, byte[] pixels) : ID3D11SubmitSignal
    {
        public ulong SignalEndOfReplay(IGpuFence? fence)
        {
            Assert.False(memory.IsMapped(texture));
            Assert.Equal(pixels, memory.Bytes.AsSpan(0, pixels.Length).ToArray());
            return 1;
        }
    }
}
