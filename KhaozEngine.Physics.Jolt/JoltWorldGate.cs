using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltWorldGate
{
    internal sealed class Holder
    {
        internal int Reads;
        internal int Writes;
        internal bool QueryLease;
        internal bool MutationLease;
        internal IPhysicsBorrowedQueryLeaseState? TransientLease;
    }

    private readonly object _sync = new();
    private readonly ThreadLocal<Holder> _holders = new(static () => new Holder());
    private readonly HashSet<long> _abandoned = [];
    private long _nextTicket;
    private long _servingTicket;
    private int _readers;
    private bool _writer;

    internal Interval EnterRead(bool explicitLease = false)
    {
        Holder holder = _holders.Value!;
        if (explicitLease && (holder.QueryLease || holder.Writes > 0))
            throw new InvalidOperationException("A query lease cannot start inside another lease or a mutation.");

        if (holder.Reads == 0 && holder.Writes == 0)
        {
            lock (_sync)
            {
                while (_nextTicket != _servingTicket)
                    Monitor.Wait(_sync);
                _readers++;
            }
        }
        holder.Reads++;
        if (explicitLease)
            holder.QueryLease = true;
        return new(this, holder, write: false, explicitLease);
    }

    internal Interval EnterWrite(bool explicitLease = false)
    {
        Holder holder = _holders.Value!;
        if (holder.Reads > 0)
            throw new InvalidOperationException("A physics read interval cannot mutate its world.");
        if (explicitLease && holder.Writes > 0)
            throw new InvalidOperationException("A static mutation lease cannot start inside another mutation.");

        if (holder.Writes == 0)
        {
            lock (_sync)
            {
                long ticket = _nextTicket++;
                Monitor.PulseAll(_sync);
                try
                {
                    while (ticket != _servingTicket || _readers > 0)
                        Monitor.Wait(_sync);
                }
                catch
                {
                    if (ticket == _servingTicket)
                        AdvanceTicket();
                    else
                        _abandoned.Add(ticket);
                    throw;
                }

                _writer = true;
            }
        }
        holder.Writes++;
        if (explicitLease)
            holder.MutationLease = true;
        return new(this, holder, write: true, explicitLease);
    }

    private void ExitRead(Holder holder)
    {
        if (--holder.Reads != 0 || holder.Writes != 0)
            return;

        lock (_sync)
        {
            if (--_readers == 0)
                Monitor.PulseAll(_sync);
        }
    }

    private void ExitWrite(Holder holder)
    {
        if (--holder.Writes != 0)
            return;

        lock (_sync)
        {
            _writer = false;
            AdvanceTicket();
        }
    }

    private void AdvanceTicket()
    {
        _servingTicket++;
        while (_abandoned.Remove(_servingTicket))
            _servingTicket++;
        Monitor.PulseAll(_sync);
    }

    internal bool WaitForQueuedWriter(TimeSpan timeout)
    {
        long start = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            while (_nextTicket - _servingTicket == (_writer ? 1 : 0) + _abandoned.Count)
            {
                TimeSpan left = timeout - Stopwatch.GetElapsedTime(start);
                if (left <= TimeSpan.Zero || !Monitor.Wait(_sync, left))
                    return false;
            }
            return true;
        }
    }

    internal readonly struct Interval(JoltWorldGate gate, Holder holder, bool write, bool explicitLease) : IDisposable
    {
        internal Holder ThreadHolder => holder;
        internal bool IsHeld => write ? holder.MutationLease : holder.QueryLease;

        public void Dispose()
        {
            if (write)
            {
                if (explicitLease)
                    holder.MutationLease = false;
                gate.ExitWrite(holder);
            }
            else
            {
                if (explicitLease)
                    holder.QueryLease = false;
                gate.ExitRead(holder);
            }
        }
    }
}
