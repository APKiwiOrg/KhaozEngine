using System;

namespace KhaozEngine.Game;

internal sealed class GameAppDisposal
{
    volatile bool _disposed;
    bool _disposing;
    bool _resourcesReleased;

    internal bool IsDisposed => _disposed;

    internal void Dispose(Action releaseResources, Action closeWindow, Func<bool> windowClosed, IDisposable? instanceLock)
    {
        if (_disposed || _disposing) return;
        _disposing = true;
        try
        {
            if (!_resourcesReleased)
            {
                releaseResources();
                _resourcesReleased = true;
            }

            try { closeWindow(); }
            finally
            {
                if (windowClosed())
                {
                    _disposed = true;
                    instanceLock?.Dispose();
                }
            }
        }
        finally { _disposing = false; }
    }
}
