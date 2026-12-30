using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Navigation;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Movement;

public sealed partial class RouteCalibrationWorkTests(ITestOutputHelper output)
{
    [Fact]
    public void CalibrationWorkloadsRetainTheirLiteralWorkMix()
    {
        // Each row lists only nonzero counters, in their declaration order. The share is in whole percent.
        (string Units, PathWorkKind Dominant, int Share)[] expected =
        [
            ("neighbors Snap=2,MemberBox=2,Member=24,CertificateLabel=1,Seed=4,Pop=4096,SearchProgress=1025," +
                "Neighbor=49152",
                PathWorkKind.Neighbor, 90),
            ("links Snap=2,MemberBox=2,Member=8,CertificateLabel=1,Seed=4,Pop=8,SearchProgress=3,Neighbor=48,Link=6144," +
                "Parent=2,Reverse=1,Decode=4,Allocate=2,Copy=2",
                PathWorkKind.Link, 98),
            ("certificate Snap=2,MemberBox=2,Member=1152,CertificateLabel=256,CertificateProgress=126976",
                PathWorkKind.CertificateProgress, 98),
            ("membership Snap=2,MemberBox=2,Member=36864",
                PathWorkKind.Member, 99),
            ("snap Snap=7938",
                PathWorkKind.Snap, 100),
            ("long-reconstruction Snap=2,MemberBox=2,Member=8,CertificateLabel=1,Seed=4,Pop=8196,SearchProgress=2050," +
                "Neighbor=98304,Parent=2049,Reverse=1024,Decode=4096,Allocate=2,Copy=2048",
                PathWorkKind.Neighbor, 83),
            ("unreachable-region-4096 Snap=2,MemberBox=2,Member=8,CertificateLabel=1,Seed=4,Pop=16384," +
                "SearchProgress=4097,Neighbor=196608,Parent=4096,Reverse=2048,Decode=8190,Allocate=2,Copy=4095",
                PathWorkKind.Neighbor, 83),
        ];

        var actual = new List<(string Units, PathWorkByKind Work)>();
        var fixtures = RouteCalibrationFixture.SearchRows()
            .Concat(RouteCalibrationFixture.WholeRoutes().Where(row => row.Planner is GridPathPlanner)).ToArray();
        Assert.Equal(expected.Length, fixtures.Length);
        Assert.Equal(OperationCounts.Length, fixtures.Length);
        for (int i = 0; i < fixtures.Length; i++)
        {
            RouteCalibrationFixture fixture = fixtures[i];
            using var pool = fixture.CreatePool();
            using var request = fixture.BeginGrid(pool);
            var work = new PathWorkByKind();
            request.AdvanceForTests(new(int.MaxValue), work);
            Assert.Equal(PathPlanState.Ready, request.State);
            Assert.Equal(request.WorkSpent, work.Total);
            Assert.Equal(OperationCounts[i], $"{fixture.Name} {CalibrationWork.DescribeOperations(work)}");
            string units = $"{fixture.Name} {CalibrationWork.Describe(work)}";
            output.WriteLine(units);
            actual.Add((units, work));
        }

        Assert.Equal(expected.Select(row => row.Units), actual.Select(row => row.Units));
        for (int i = 0; i < expected.Length; i++)
        {
            var (_, dominant, share) = expected[i];
            var (units, work) = actual[i];
            Assert.Equal(work[dominant], Enum.GetValues<PathWorkKind>()
                .Where(kind => kind != PathWorkKind.Count).Max(kind => work[kind]));
            Assert.True(work[dominant] * 100 >= share * work.Total,
                $"{units}: {dominant} must account for at least {share}%");
        }
    }
}

internal static partial class CalibrationWork
{
    internal static string Describe(PathWorkByKind work)
        => string.Join(",", Enum.GetValues<PathWorkKind>()
            .Where(kind => kind != PathWorkKind.Count && work[kind] != 0)
            .Select(kind => $"{kind}={work[kind]}"));
}
