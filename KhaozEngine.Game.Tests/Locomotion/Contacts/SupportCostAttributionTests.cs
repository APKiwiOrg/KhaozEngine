using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal static class SupportCostAttributionTests
{
    internal sealed record PhaseRow(string Phase, int Calls, long Bytes, double Microseconds, int Collections);

    internal sealed class PhaseRecorder(bool timing)
    {
        readonly ContactAllocationPhase[] stack = new ContactAllocationPhase[64];
        readonly int[] calls = new int[Enum.GetValues<ContactAllocationPhase>().Length];
        readonly long[] ticks = new long[Enum.GetValues<ContactAllocationPhase>().Length];
        readonly int[] collections = new int[Enum.GetValues<ContactAllocationPhase>().Length];
        internal long[] Bytes { get; } = new long[Enum.GetValues<ContactAllocationPhase>().Length];
        internal int Depth { get; private set; }
        bool active;
        long previousBytes, previousTicks;
        int previousCollections;

        internal void Reset()
        {
            Array.Clear(calls);
            Array.Clear(ticks);
            Array.Clear(collections);
            Array.Clear(Bytes);
            active = true;
            Depth = 0;
        }

        internal void Observe(ContactAllocationPhase phase, bool entering)
        {
            if (!active) return;
            long nowBytes = GC.GetAllocatedBytesForCurrentThread();
            long nowTicks = timing ? Stopwatch.GetTimestamp() : 0;
            int nowCollections = GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2);
            if (Depth > 0)
            {
                int current = (int)stack[Depth - 1];
                Bytes[current] += nowBytes - previousBytes;
                ticks[current] += nowTicks - previousTicks;
                collections[current] += nowCollections - previousCollections;
            }
            previousBytes = nowBytes;
            previousTicks = nowTicks;
            previousCollections = nowCollections;
            if (entering)
            {
                stack[Depth++] = phase;
                calls[(int)phase]++;
            }
            else
            {
                if (Depth == 0 || stack[Depth - 1] != phase) throw new InvalidOperationException("Unbalanced support phase.");
                Depth--;
            }
        }

        internal PhaseRow[] Rows() => Enum.GetValues<ContactAllocationPhase>()
            .Where(p => calls[(int)p] > 0).Select(p => new PhaseRow(p.ToString(), calls[(int)p],
                Bytes[(int)p], ticks[(int)p] * 1_000_000d / Stopwatch.Frequency, collections[(int)p])).ToArray();
    }
}
