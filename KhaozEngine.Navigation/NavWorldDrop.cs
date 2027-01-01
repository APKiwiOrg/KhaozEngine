using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>A drop on a route: both ends, and over a path world the blocks under them.</summary>
internal readonly record struct NavRouteDrop(NavDropTraversal Traversal, NavWorldDrop? World);

/// <summary>A drop over a path world. Its body takes a hold on the blocks of both ends before it runs for the edge, and
/// from then on the map may change as it likes.</summary>
internal sealed unsafe class NavWorldDrop(NavPathWorld world, NavPathStands stands, khaoz_nav_stand from, khaoz_nav_stand to,
    khaoz_nav_drop_trial trial)
{
    private NavNativeHandle? _hold;

    /// <summary>What the file of the source keeps of a drop down a slope, and nothing for one over an edge.</summary>
    internal NavWorldDescent? Descent { get; init; }

    /// <summary>The time of one slice and the most slices with which the bake proved the drop.</summary>
    internal (float Seconds, int Count) Slices => (trial.slice_seconds, (int)trial.slices);

    /// <summary>Whether no change ran since the route was last found current.</summary>
    internal bool IsOnTheSameMap => stands.IsOnTheSameMap;

    internal bool IsHeld => _hold is { IsClosed: false };

    /// <summary>Whether the owner of the world ended the hold, after which nobody can tell the landing.</summary>
    internal bool IsLost => _hold is { IsClosed: true };

    /// <summary>Takes the hold in one step with a last look at the route. Without it nobody may run for the edge.</summary>
    internal bool TakeHold()
    {
        if (IsHeld) return true;
        var question = new HoldQuestion(stands, from, to);
        bool current = stands.TryAsk(ref question);
        if (question.Hold is not { } hold) return false;
        if (!current || !world.KeepDrop(hold))
        {
            hold.Dispose();
            return false;
        }
        _hold = hold;
        return true;
    }

    /// <summary>Whether feet belong to the landing, as the held blocks have it. Without a hold none do.</summary>
    internal bool Lands(Vector3 feet)
    {
        if (_hold is not { } hold) return false;
        khaoz_nav_vector point = NavNativeQuery.Vector(feet);
        khaoz_nav_stand under;
        khaoz_nav_world_verdict found;
        int status = khaoz_nav_world_stands_under(hold.Token, &point, 1, &under, &found);
        GC.KeepAlive(hold);
        // The owner of the world ends the holds of bodies in the air, and then there is no landing any more.
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE && hold.IsClosed) return false;
        NavNativeStatus.ThrowIfFailed(status, "stand");
        return found.verdict == (byte)khaoz_nav_verdict.KHAOZ_NAV_VERDICT_YES &&
            under.x == to.x && under.z == to.z && under.rank == to.rank;
    }

    /// <summary>Ends the hold, if there is one.</summary>
    internal void LetGo()
    {
        _hold?.Dispose();
        _hold = null;
    }

    private struct HoldQuestion(NavPathStands stands, khaoz_nav_stand from, khaoz_nav_stand to) : INavRouteQuestion
    {
        internal NavNativeHandle? Hold { get; private set; }

        public void Ask()
        {
            Hold?.Dispose();
            khaoz_nav_block_place source = Block(from), landing = Block(to);
            Hold = source.x == landing.x && source.z == landing.z ? stands.HoldDrop([source]) : stands.HoldDrop([source, landing]);
        }

        private static khaoz_nav_block_place Block(khaoz_nav_stand stand)
            => new() { x = stand.x >> NavWorldFrame.BlockShift, z = stand.z >> NavWorldFrame.BlockShift };
    }
}
