using System.Diagnostics;

namespace KhaozEngine.Physics.Jolt;

internal struct JoltRebaseProfile
{
    internal long Started;
    internal long Previewed;
    internal long MatchedInventory;
    internal long PlacedEvidence;
    internal long StagedEvidence;
    internal long CommittedNative;
    internal long PublishedEvidence;
    internal JoltRebaseWork Work;

    internal readonly long Timestamp() => Started == 0 ? 0 : Stopwatch.GetTimestamp();
}
