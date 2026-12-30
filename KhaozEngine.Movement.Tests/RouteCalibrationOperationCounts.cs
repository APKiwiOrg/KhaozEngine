using System;
using System.Linq;
using KhaozEngine.Navigation;
using Xunit;
using Phase = KhaozEngine.Navigation.GridPathPlanner.SearchPhase;

namespace KhaozEngine.Tests.Movement;

public sealed partial class RouteCalibrationWorkTests
{
    // Each row lists the nonzero operation counts, in work kind declaration order.
    static readonly string[] OperationCounts =
    [
        "neighbors Snap=1,MemberBox=1,Member=6,CertificateLabel=1,Seed=1,Pop=1024,SearchProgress=1025,Neighbor=8192",
        "links Snap=1,MemberBox=1,Member=2,CertificateLabel=1,Seed=1,Pop=2,SearchProgress=3,Neighbor=8,Link=2048," +
            "Parent=2,Reverse=1,Decode=2,Allocate=1,Copy=2",
        "certificate Snap=1,MemberBox=1,Member=288,CertificateLabel=256,CertificateProgress=126976",
        "membership Snap=1,MemberBox=1,Member=9216",
        "snap Snap=3969",
        "long-reconstruction Snap=1,MemberBox=1,Member=2,CertificateLabel=1,Seed=1,Pop=2049,SearchProgress=2050," +
            "Neighbor=16384,Parent=2049,Reverse=1024,Decode=2048,Allocate=1,Copy=2048",
        "unreachable-region-4096 Snap=1,MemberBox=1,Member=2,CertificateLabel=1,Seed=1,Pop=4096,SearchProgress=4097," +
            "Neighbor=32768,Parent=4096,Reverse=2048,Decode=4095,Allocate=1,Copy=4095",
    ];
}

internal static partial class CalibrationWork
{
    internal static string DescribeOperations(PathWorkByKind work)
        => string.Join(",", Enum.GetValues<PathWorkKind>()
            .Where(kind => kind != PathWorkKind.Count && work[kind] != 0)
            .Select(kind => $"{kind}={Operations(work, kind)}"));

    internal static long Operations(PathWorkByKind work, PathWorkKind kind)
    {
        long count = Math.DivRem(work[kind], WeightOf(kind), out long remainder);
        Assert.Equal(0, remainder);
        return count;
    }

    internal static int WeightOf(PathWorkKind kind) => PathWorkWeights.For((Phase)kind);
}
