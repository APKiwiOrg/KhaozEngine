using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

/// <summary>A native question spread over several owner calls, on the search of its slot.</summary>
internal abstract class NavNativePathRequest : LeasedPathRequest
{
    private readonly NavNativeWorkspaces _pool;
    private readonly Vector3 _start;
    private bool _stopped;

    private protected NavNativePathRequest(NavNativeWorkspaces pool, Vector3 start)
        : base(pool)
    {
        _pool = pool;
        _start = start;
    }

    public sealed override bool StartsFrom(Vector3 feet)
        => SameBits(_start, feet) || SharesStart(_start, feet);

    internal static bool SameBits(Vector3 first, Vector3 second)
        => SameBits(first.X, second.X) && SameBits(first.Y, second.Y) && SameBits(first.Z, second.Z);

    private protected abstract bool SharesStart(Vector3 start, Vector3 feet);

    /// <summary>The view to ask and the question from the frozen start.</summary>
    private protected abstract (NavNativeHandle View, NavNativeQuery Query) Freeze(Vector3 start);

    /// <summary>Sees a finished route before it is published.</summary>
    private protected virtual void Finished(NavPath path, in khaoz_nav_answer answer)
    {
    }

    private protected sealed override NavPath? RunSlice(int quota, ref int spent)
    {
        khaoz_nav_answer answer;
        NavNativeSearch search = _pool.SearchAt(Slot);
        // A limit of zero runs to the end, and an advance always has at least one unit.
        uint limit = (uint)Math.Max(quota - spent, 1);
        if (!_stopped)
        {
            (NavNativeHandle view, NavNativeQuery query) = Freeze(_start);
            answer = search.Start(view, query, limit);
        }
        else
            answer = search.Resume(limit);

        // The first operation of a call always runs, so a call can spend more than its limit.
        spent = checked(spent + (int)answer.work_spent);
        _stopped = answer.state == (byte)khaoz_nav_state.KHAOZ_NAV_STATE_WORK_LIMIT;
        if (_stopped) return null;

        NavPath path = search.Path(answer);
        Finished(path, answer);
        return path;
    }

    private protected sealed override void ClearLease()
    {
        if (!_stopped) return;
        _stopped = false;
        _pool.GiveUp(Slot);
    }

    private static bool SameBits(float first, float second)
        => BitConverter.SingleToInt32Bits(first) == BitConverter.SingleToInt32Bits(second);
}
