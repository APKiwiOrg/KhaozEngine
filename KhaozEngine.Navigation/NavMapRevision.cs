using System.Threading;

namespace KhaozEngine.Navigation;

/// <summary>Counts the changes of a path world for readers that never wait. It is odd while a change runs.</summary>
internal sealed class NavMapRevision(long first = 0)
{
    private readonly Lock _writers = new();
    // A loader that never rests would bring a count of 32 bits back to a revision that a route still remembers.
    private long _now = first;

    internal long Now => Volatile.Read(ref _now);

    /// <summary>Whether no change ran at a revision.</summary>
    internal static bool IsSettled(long revision) => (revision & 1) == 0;

    /// <summary>Whether the map is still as it was at a revision. A revision at which a change ran names no map.</summary>
    internal bool IsStill(long revision) => IsSettled(revision) && Now == revision;

    /// <summary>Begins a change once the one before it has ended.</summary>
    internal Running BeginChange() => new(this);

    /// <summary>A change that runs until it is disposed.</summary>
    internal readonly ref struct Running
    {
        private readonly NavMapRevision _owner;

        internal Running(NavMapRevision owner)
        {
            _owner = owner;
            owner._writers.Enter();
            Interlocked.Increment(ref owner._now);
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _owner._now);
            _owner._writers.Exit();
        }
    }
}
