using System;

namespace KhaozEngine.TileWorld;

/// <summary>Permission to prove a water bed. A worker job and an explicit call can have one, Draw cannot.</summary>
internal sealed class TileWaterProof
{
    readonly Gate _gate;

    TileWaterProof(Gate gate) => _gate = gate;

    /// <summary>Opens every proof, so a permission that is used inside Draw is refused as well.</summary>
    internal void Begin()
    {
        _gate.RequireOutsideDraw();
        _gate.Observed?.Invoke();
    }

    /// <summary>The only source of permissions of one view.</summary>
    internal sealed class Gate
    {
        int _drawingThread;

        /// <summary>Headless witness of every proof, called on the thread that runs it.</summary>
        internal Action? Observed { get; set; }

        internal TileWaterProof Permit()
        {
            RequireOutsideDraw();
            return new TileWaterProof(this);
        }

        internal void RequireOutsideDraw()
        {
            if (_drawingThread == Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("TileWorldView.Draw cannot prove a water bed.");
        }

        internal void EnterDraw() => _drawingThread = Environment.CurrentManagedThreadId;

        internal void LeaveDraw() => _drawingThread = 0;
    }
}
