using System;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.TileWorld;

/// <summary>Points where a test can watch or hold the next request to a mirror. Each one fires once. Only tests set anything here.</summary>
internal sealed class TileMirrorGates
{
    private Handoff? _beforeBorrow, _beforePublish;
    private TaskCompletionSource? _beforeWriter;

    internal void BeforeBorrow()
    {
        if (_beforeBorrow is not null) Interlocked.Exchange(ref _beforeBorrow, null)?.Pause();
    }

    internal void BeforeWriter() => Interlocked.Exchange(ref _beforeWriter, null)?.SetResult();
    internal void BeforePublish() => Interlocked.Exchange(ref _beforePublish, null)?.Pause();

    internal Task ObserveNextWriter() =>
        (_beforeWriter = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    internal Task HoldNextWriter(ManualResetEventSlim release) => (_beforePublish = new(release)).Reached.Task;
    internal Task HoldNextBorrow(ManualResetEventSlim release) => (_beforeBorrow = new(release)).Reached.Task;

    private sealed class Handoff(ManualResetEventSlim release)
    {
        internal readonly TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Pause()
        {
            Reached.SetResult();
            release.Wait();
        }
    }
}
