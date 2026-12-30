using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The rows of a draw queue, which refuse every change while one of their reads is open.</summary>
internal sealed class DrawRows<T> where T : struct
{
    readonly List<T> _rows = new();
    int _reads;

    internal IReadOnlyList<T> Items => _rows;

    // The span of a list goes on showing the old rows when the list grows, so a change has to wait for the reads.
    internal List<T> Change() => _reads == 0 ? _rows
        : throw new InvalidOperationException("A draw queue cannot change while its rows are being read.");

    internal Reading Read() => new(this);

    /// <summary>One read of the rows without copying them. Reads may nest, and each lasts until it is disposed.</summary>
    internal ref struct Reading
    {
        DrawRows<T>? _queue;

        internal Reading(DrawRows<T> queue)
        {
            _queue = queue;
            queue._reads++;
            Rows = CollectionsMarshal.AsSpan(queue._rows);
        }

        internal ReadOnlySpan<T> Rows { get; }

        public void Dispose()
        {
            if (_queue is { } queue) queue._reads--;
            _queue = null;
        }
    }
}
