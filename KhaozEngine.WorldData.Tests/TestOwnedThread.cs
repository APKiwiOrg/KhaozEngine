using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>An actor on a thread of its own, so that no wait depends on a free thread of the pool.</summary>
internal sealed class TestOwnedThread
{
    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(2);
    private readonly Thread _thread;
    private Exception? _failure;

    private TestOwnedThread(Action action) => _thread = new(() =>
    {
        try { action(); }
        catch (Exception error) { _failure = error; }
    })
    { IsBackground = true };

    internal static TestOwnedThread Start(Action action)
    {
        var actor = new TestOwnedThread(action);
        actor._thread.Start();
        return actor;
    }

    internal static void Await(ManualResetEventSlim signal) =>
        Assert.True(signal.Wait(HangGuard), "The actor never reached its gate.");

    /// <summary>Waits for the end and throws what the actor threw.</summary>
    internal void Join()
    {
        Assert.True(_thread.Join(HangGuard), "The actor never finished.");
        if (_failure is not null) ExceptionDispatchInfo.Throw(_failure);
    }
}
