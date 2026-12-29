using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace KhaozEngine.TileWorld;

// A handle comes here when it has left its table and what is true without it is written down. The end of a call
// releases each of them once, whatever another one throws, and the outermost call then throws the first failure.
internal sealed class TileSceneRelease
{
    readonly Queue<Action> _detached = new();
    ExceptionDispatchInfo? _first;
    int _calls;

    internal Call Enter() => new(this);

    internal void Add(Action release) => _detached.Enqueue(release);

    internal void Add<T>(Action<T> release, T handle) => _detached.Enqueue(() => release(handle));

    /// <summary>Keeps the failure that ends a call, so a release that throws after it cannot replace it.</summary>
    internal void Fail(Exception failure) => _first ??= ExceptionDispatchInfo.Capture(failure);

    internal readonly struct Call : IDisposable
    {
        readonly TileSceneRelease _release;

        internal Call(TileSceneRelease release)
        {
            _release = release;
            _release._calls++;
        }

        public void Dispose()
        {
            while (_release._detached.TryDequeue(out Action? next))
            {
                try { next(); }
                catch (Exception failure) { _release.Fail(failure); }
            }
            if (--_release._calls != 0 || _release._first is not { } first) return;
            _release._first = null;
            first.Throw();
        }
    }
}
