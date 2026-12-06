using System;
using System.Collections.Generic;
using System.Threading;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>
    /// DEFERRED DISPOSAL (V-F9): a native destroy held back until the device timeline has passed the value of the
    /// last submission that could still be reading the thing being destroyed.
    ///
    /// <para><b>WHAT IT CONVERTS, AND FROM WHAT.</b> "Mid-life resource disposal racing queued async work" is one
    /// of the four defects the cross-platform GPU workflow header records as fixed engine-side, and it was fixed
    /// by CONVENTION: callers drain before they dispose, and every caller that forgets is a use-after-free the GPU
    /// finds. Recording a timeline value at <c>Dispose</c> and destroying only once the counter passes it makes
    /// the same guarantee STRUCTURAL. The engine's own <c>WaitForIdle</c> calls stay exactly where they are,
    /// because they are the seam's contract.</para>
    ///
    /// <para><b>A VALUE AND A CALLBACK, because there is nothing else to be generic over yet.</b> No resource type
    /// exists on this backend: buffers, textures and samplers arrived with row 9
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/519) and command pools with row 7
    /// (https://github.com/APKiwiOrg/KhaozEngine/issues/517), and row 7 is why this list is here now rather than
    /// with the first resource. A list over <c>Action</c> is what lets both rows hand it their own destroy without
    /// this type learning either one, and it is why row 7's command lists need no refcount of their own.</para>
    ///
    /// <para><b>OUT-OF-ORDER VALUES ARE ORDINARY, so a drain scans the WHOLE list.</b> Values are allocated by the
    /// submit path and resources are retired by whoever disposes them, so a resource retired later can easily
    /// carry a lower value than one retired earlier. A drain that stopped at the first entry whose value had not
    /// passed would strand every entry behind it, which on a long run is a leak that looks like a memory
    /// regression rather than like a bug in a drain.</para>
    ///
    /// <para><b>CALLBACKS RUN OUTSIDE THE LOCK.</b> The ready entries are taken off the list under the lock and
    /// invoked after it is released, so a destroy that retires something else (a compound resource freeing its
    /// parts) appends to a list nobody is iterating.</para>
    ///
    /// <para>A failed destroy is logged and retained for windowed close while independent callbacks continue.</para>
    /// </summary>
    internal sealed class VulkanRetireList
    {
        static readonly ILogger log = Log.For<VulkanRetireList>();

        readonly object _gate = new();
        readonly List<Entry> _entries = new();
        readonly ILogger _log;
        Exception? _failedRelease;

        internal Exception? FailedRelease => Volatile.Read(ref _failedRelease);

        /// <param name="logger">The sink, or null for this type's own category logger.</param>
        internal VulkanRetireList(ILogger? logger = null) => _log = logger ?? log;

        /// <summary>How many destroys are still held back. A number that climbs and never settles on a running
        /// device means frames stopped or nothing is draining, which is the reading MV6's allocation counts are
        /// taken against.</summary>
        internal int Count
        {
            get { lock (_gate) return _entries.Count; }
        }

        /// <summary>
        /// Hold <paramref name="destroy"/> back until the timeline passes <paramref name="value"/>.
        /// <para>
        /// <paramref name="value"/> is the device's CURRENT timeline value at the moment of disposal, which is the
        /// last value allocated to a submission. It is the right value because every submission that could have
        /// referenced this resource has already been made, so a counter that has reached it has finished all of
        /// them. A value of 0 means nothing has ever been submitted, and such an entry is released by the very
        /// next drain, which is correct rather than a special case: a resource nothing has ever referenced is safe
        /// to destroy immediately.
        /// </para>
        /// </summary>
        /// <param name="value">The timeline value that must be passed before the destroy runs.</param>
        /// <param name="destroy">The native destroy. Called at most once, on whichever thread drains.</param>
        internal void Retire(ulong value, Action destroy)
        {
            ArgumentNullException.ThrowIfNull(destroy);

            try
            {
                lock (_gate) _entries.Add(new Entry(value, destroy));
            }
            catch (Exception error)
            {
                RecordFailedRelease(error);
                throw;
            }
        }

        /// <summary>
        /// Run every held destroy at or below the safe completion ceiling, and leave the rest. Used at the frame
        /// boundary and after an idle wait has proved its captured allocation high-water safe.
        /// <para>
        /// IDEMPOTENT AND SAFE TO CALL AT ANY CADENCE. A second drain at the same completed value finds nothing
        /// left to do, because everything ready was removed by the first one, and a drain on an empty list touches
        /// no lock-protected state beyond one length read.
        /// </para>
        /// </summary>
        /// <param name="completedValue">The timeline's completed value, from
        /// <see cref="VulkanTimeline.CompletedValue"/>, or an allocation cutoff proven safe by an idle wait.</param>
        /// <returns>How many destroys ran.</returns>
        internal int Drain(ulong completedValue) => Release(completedValue);

        /// <summary>
        /// Run EVERY held destroy regardless of its value. The teardown drain, and legal in exactly one place: the
        /// device's own <c>Dispose</c>, AFTER its <c>vkDeviceWaitIdle</c> has returned. At that point the GPU is
        /// idle by definition, so every recorded value has been passed and the values have nothing left to say.
        /// </summary>
        /// <returns>How many destroys ran.</returns>
        internal int DrainAll() => Release(ulong.MaxValue);

        /// <summary>
        /// Drop every held destroy WITHOUT running it, and report how many were dropped. For the one case where
        /// running them would be the bug: the device is already DEAD, either destroyed or lost, so
        /// <c>vkDestroyDevice</c> (or the driver) already destroyed every object made from it and a destroy call
        /// now is a call against freed memory, which on the Vulkan path aborts the process through the loader
        /// rather than failing quietly.
        /// </summary>
        /// <returns>How many destroys were dropped.</returns>
        internal int Abandon()
        {
            lock (_gate)
            {
                int dropped = _entries.Count;
                _entries.Clear();
                return dropped;
            }
        }

        // The shared body of both drains: take every entry whose value is at or below the ceiling off the list under
        // the lock, then invoke them with the lock released. Order is preserved, so destroys run in the order they
        // were retired, which is the order a reader of a native call log expects.
        //
        // A CEILING RATHER THAN A PREDICATE. Drain runs at every present, and a lambda capturing the completed value
        // cost a closure and a delegate, 88 bytes, on every call whether or not anything was due. The teardown drain
        // passes ulong.MaxValue, which every value is at or below.
        int Release(ulong ceiling)
        {
            List<Entry>? due = null;

            lock (_gate)
            {
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    if (_entries[i].Value > ceiling) continue;
                    (due ??= new List<Entry>()).Add(_entries[i]);
                }

                if (due is null) return 0;

                // Build the whole snapshot before removing entries so an allocation failure leaves ownership intact.
                int retained = 0;
                for (int i = 0; i < _entries.Count; i++)
                    if (_entries[i].Value > ceiling) _entries[retained++] = _entries[i];
                _entries.RemoveRange(retained, due.Count);
            }

            // The snapshot is reversed, so walk it backwards to release children in retirement order.
            for (int i = due.Count - 1; i >= 0; i--) Invoke(due[i]);
            return due.Count;
        }

        void Invoke(in Entry entry)
        {
            try
            {
                entry.Destroy();
            }
            catch (Exception error)
            {
                RecordFailedRelease(error);
                VulkanCloseSequence.BestEffort(() => _log.Warn(
                    $"A deferred native Vulkan destroy failed with {error.GetType().Name}: {error.Message}."));
            }
        }

        internal void RecordFailedRelease(Exception error)
            => Interlocked.CompareExchange(ref _failedRelease, error, null);

        readonly struct Entry
        {
            internal Entry(ulong value, Action destroy)
            {
                Value = value;
                Destroy = destroy;
            }

            internal ulong Value { get; }

            internal Action Destroy { get; }
        }
    }
}
