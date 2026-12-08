using System;
using System.Runtime.ExceptionServices;

namespace KhaozEngine.Game;

internal sealed class GameAppDisposal
{
    volatile bool _disposed;
    bool _disposing;
    bool _resourcesReleased;
    ExceptionDispatchInfo? _failure;

    internal bool IsDisposed => _disposed;

    internal void Dispose(Action validateWindow, Func<ExceptionDispatchInfo?> prepareWindow, Action closeWindow,
        Func<bool> windowClosed, IDisposable? instanceLock, params Action[] releaseSteps)
    {
        if (_disposed) return;
        validateWindow();
        if (_disposed || _disposing) return;
        _disposing = true;
        try
        {
            var preparationFailure = prepareWindow();
            _failure ??= preparationFailure;
            if (!_resourcesReleased)
            {
                foreach (var step in releaseSteps) Release(step);
                _resourcesReleased = true;
            }

            try { closeWindow(); }
            catch (Exception failure) when (windowClosed())
            {
                _failure ??= ExceptionDispatchInfo.Capture(failure);
            }

            if (!windowClosed()) return;
            _disposed = true;
            if (instanceLock is not null) Release(instanceLock.Dispose);

            var saved = _failure;
            _failure = null;
            saved?.Throw();
        }
        finally { _disposing = false; }
    }

    void Release(Action release)
    {
        try { release(); }
        catch (Exception failure) { _failure ??= ExceptionDispatchInfo.Capture(failure); }
    }
}
