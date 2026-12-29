using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace KhaozEngine.TileWorld;

// A handle comes here when it has left its table and what is true without it is written down. The end of a call
// releases each of them once, whatever another one throws. The outermost call then throws the failure that ended its
// work, or else the first one of a release.
internal sealed class TileSceneRelease
{
    readonly Queue<Action> _detached = new();
    ExceptionDispatchInfo? _ended;
    ExceptionDispatchInfo? _refused;
    int _calls;

    internal Call Enter() => new(this);

    internal void Add(Action release) => _detached.Enqueue(release);

    internal void Add<T>(Action<T> release, T handle) => _detached.Enqueue(() => release(handle));

    /// <summary>Keeps the failure that ends a call, so no release that throws can replace it.</summary>
    internal void Fail(Exception failure) => _ended ??= ExceptionDispatchInfo.Capture(failure);

    internal readonly struct Call : IDisposable
    {
        readonly TileSceneRelease _release;

        internal Call(TileSceneRelease release)
        {
            _release = release;
            _release._calls++;
        }

        /// <summary>Keeps the failure that leaves the outermost call. A call inside of it can still be handled.</summary>
        internal void Fail(Exception failure)
        {
            if (_release._calls == 1) _release.Fail(failure);
        }

        public void Dispose()
        {
            while (_release._detached.TryDequeue(out Action? next))
            {
                try { next(); }
                catch (Exception failure) { _release._refused ??= ExceptionDispatchInfo.Capture(failure); }
            }
            if (--_release._calls != 0) return;
            ExceptionDispatchInfo? thrown = _release._ended ?? _release._refused;
            _release._ended = _release._refused = null;
            thrown?.Throw();
        }
    }
}
