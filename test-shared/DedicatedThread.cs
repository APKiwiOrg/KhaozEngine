using System;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Tests;

/// <summary>Runs test work on a new thread of its own and reports it as a task, so a bounded wait for it never needs a free pool thread.</summary>
internal static class DedicatedThread
{
    public static Task Run(Action work)
        => Run(() =>
        {
            work();
            return true;
        });

    public static Task Run(Func<Task> work)
        => Run(async () =>
        {
            await work();
            return true;
        });

    // Thread.Start flows ExecutionContext. The context keeps awaits, including Task.Yield, on owned
    // threads too, so a timed handshake never depends on a pool continuation getting scheduled.
    public static Task<T> Run<T>(Func<Task<T>> work)
        => Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new OwnedContinuationContext());
            return work().GetAwaiter().GetResult();
        });

    public static Task<T> Run<T>(Func<T> work)
    {
        // With RunContinuationsAsynchronously, WaitAsync on this task would need a pool thread to see it end.
        var completion = new TaskCompletionSource<T>();
        new Thread(() =>
        {
            T result;
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
                return;
            }

            completion.SetResult(result);
        })
        { IsBackground = true, Name = "test-actor" }.Start();
        return completion.Task;
    }

    /// <summary>Waits a bounded time for a task that the product completes, without the pool thread that Task.WaitAsync can need.</summary>
    public static async Task<T> WaitAsync<T>(Task<T> task, TimeSpan limit)
    {
        await Run(() =>
        {
            if (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(limit)) throw new TimeoutException();
        });
        return await task;
    }

    private sealed class OwnedContinuationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state)
            => _ = Run(() =>
            {
                SetSynchronizationContext(this);
                callback(state);
            });
    }
}
