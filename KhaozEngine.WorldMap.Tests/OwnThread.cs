using System;
using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Tests.WorldMap;

/// <summary>Starts work on a thread of its own, so a test that waits for it never needs a free pool thread.</summary>
static class OwnThread
{
    internal static Task<T> Run<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal static Task Run(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
