using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

/// <summary>A region predicate that owns its inputs and can be called without a bound delegate.</summary>
internal abstract class NavGoalPredicate
{
    internal abstract bool Contains(Vector3 feetPosition);

    /// <summary>Writes this goal into the native form. False when only <see cref="Contains"/> can judge it.</summary>
    internal virtual bool TryDescribe(ref khaoz_nav_goal goal) => false;
}
