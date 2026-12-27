using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Resident allocation owners shared by the preparation admissions of one residency.</summary>
internal sealed class MapPreparationResidentOwners
{
    readonly Dictionary<object, Entry> _entries = new(ReferenceEqualityComparer.Instance);

    internal IDisposable Register(object identity, long bytes, Func<long, IDisposable> retain)
    {
        lock (_entries)
        {
            if (_entries.ContainsKey(identity)) throw new InvalidOperationException("Preparation inventory already has a resident owner.");
            var entry = new Entry(bytes, retain(bytes));
            _entries.Add(identity, entry);
            return new Lease(this, identity, entry);
        }
    }

    internal IDisposable? Borrow(object identity, long bytes)
    {
        lock (_entries)
        {
            if (!_entries.TryGetValue(identity, out var entry)) return null;
            if (entry.Bytes != bytes)
                throw new InvalidOperationException($"Resident inventory owns {entry.Bytes} bytes but its borrower requested {bytes} bytes.");
            checked { entry.Owners++; }
            return new Lease(this, identity, entry);
        }
    }

    sealed class Entry(long bytes, IDisposable charge)
    {
        internal long Bytes => bytes;
        internal IDisposable Charge => charge;
        internal int Owners = 1;
    }

    sealed class Lease(MapPreparationResidentOwners owner, object identity, Entry entry) : IDisposable
    {
        bool _disposed;
        public void Dispose()
        {
            lock (owner._entries)
            {
                if (_disposed) return;
                _disposed = true;
                if (--entry.Owners != 0) return;
                owner._entries.Remove(identity);
            }
            entry.Charge.Dispose();
        }
    }
}
