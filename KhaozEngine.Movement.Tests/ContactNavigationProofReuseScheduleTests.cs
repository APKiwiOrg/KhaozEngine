using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Threading;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.ContactNavigationFixture;

namespace KhaozEngine.Tests.Movement;

public sealed class ContactNavigationProofReuseScheduleTests
{
    [Fact]
    public void ReferencePolicyPropagatesToEveryPhaseWithoutSeeding()
    {
        using var fixture = new ContactNavigationReuseFixture();
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            fixture.OnHeight = (_, _) => Assert.True(SupportReferenceEvaluation.Active);
            using var reference = SupportReferenceEvaluation.Begin();
            fixture.Build(new(3) { UseStableContactHoldReuse = true });
            var counts = SupportQueryDiagnostics.Snapshot();
            Assert.True(counts.Volumes > 0);
            Assert.Equal(0, counts.FootprintReuseHits);
            Assert.Equal(0, counts.FootprintReuseStores);
            Assert.Equal(0, counts.InitialHoldReuseHits);
            ContactNavigationReuseFixture.Released();
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }
        Assert.False(SupportReferenceEvaluation.Active);
    }
}
