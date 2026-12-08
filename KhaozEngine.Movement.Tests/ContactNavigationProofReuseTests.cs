using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Locomotion.Fixtures;
using KhaozEngine.Tests.Movement.Fixtures;
using KhaozEngine.Tests.Physics;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.ContactNavigationFixture;

namespace KhaozEngine.Tests.Movement;

public class ContactNavigationProofReuseTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EqualRestingAnchorsKeepOriginalRawSourceAndLayer(bool parallel)
    {
        var sources = new ContactNavigationSources();
        Vector3 a = new(0.5f, 0, 0.5f), b = new(0.5f, 2, 0.5f), c = new(1.5f, 0, 0.5f);
        var rawA = new ContactNavigationRawSource(0, 0, 1, 0);
        var rawB = new ContactNavigationRawSource(0, 0, 3, BitConverter.SingleToInt32Bits(2));
        var rawC = new ContactNavigationRawSource(1, 0, 2, 0);
        if (parallel)
        {
            var band = new ContactAdmissionBand(0, 2);
            band.Sources.Add((a, rawA, 1));
            band.Sources.Add((b, rawB, 3));
            band.Sources.Add((c, rawC, 6));
            // Compact accepted samples independently of their original ordinals.
            band.Keep(0, [new(true, 0, 4), new(true, 2, 4)]);
            band.Keep(1, [new(true, 0, 4)]);
            ContactAdmissionBand.MergeSources([band], new ContactNavigationCutoff(), sources);
        }
        else
        {
            sources.Record(a, rawA);
            sources.Record(b, rawB);
            sources.Record(c, rawC);
        }
        var lower = NavGrid.FromSurfaces(2, 1, 1, 0, 0, (_, _) => new(true, 0, 4), 0.2f, 1);
        var upper = NavGrid.FromSurfaces(2, 1, 1, 0, 0, (x, _) => new(x == 0, 2, 4), 0.2f, 1);
        var space = new NavSpace([lower, upper], []);
        sources.BindLayers(space);
        var rested = ContactNavigationProof.WithRestingHeights(space, new Dictionary<Vector3, float>
        { [a] = 2.5f, [b] = 2.5f, [c] = 2.5f });
        Assert.Equal(rested.Layers[0].RestingHeightAt(0, 0), rested.Layers[1].RestingHeightAt(0, 0));
        Assert.True(sources.TryGet(0, 0, 0, out var firstSource));
        Assert.True(sources.TryGet(1, 0, 0, out var secondSource));
        Assert.True(sources.TryGet(0, 1, 0, out var columnSource));
        Assert.Equal(new ContactNavigationSource(rawA, 0), firstSource);
        Assert.Equal(new ContactNavigationSource(rawB, 1), secondSource);
        Assert.Equal(new ContactNavigationSource(rawC, 0), columnSource);
        Assert.NotEqual(firstSource.Raw.SurfaceOrdinal, secondSource.Raw.SurfaceOrdinal);
        Assert.NotEqual(new SupportFootprintReuseDomain(this, firstSource), new(this, secondSource));
        Assert.False(sources.TryGet(1, 1, 0, out _));
        var ambiguous = new ContactNavigationSources();
        ambiguous.Record(a, rawA);
        ambiguous.Record(a, rawA with { SurfaceOrdinal = 5 });
        ambiguous.BindLayers(space);
        Assert.False(ambiguous.TryGet(0, 0, 0, out _));
        Assert.False(ambiguous.TryGet(1, 0, 0, out _));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SourceScopeKeepsAnalyticBindingAndMediumRoutes(bool physicsWins, bool fail)
    {
        using var fixture = new ContactNavigationReuseFixture(physicsWins);
        fixture.FailProvider = fail;
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            var reference = Run(false);
            SupportQueryDiagnostics.Reset();
            var reused = Run(true);
            Assert.Equal(reference.Trace, reused.Trace);
            Assert.Equal(reference.Finds, reused.Finds);
            Assert.Equal(reference.Results, reused.Results);
            Assert.Equal(reference.Failure, reused.Failure);
            Assert.Equal(reference.Routes, reused.Routes);
            Assert.Equal(reference.Counts.AnalyticSamples, reused.Counts.AnalyticSamples);
            Assert.Equal(reference.Counts.Bindings, reused.Counts.Bindings);
            Assert.Equal(0, reused.Counts.FootprintReuseHits);
            Assert.Equal(0, reused.Counts.InitialHoldReuseHits);
            Assert.NotEmpty(reused.Trace);
            Assert.True(reused.Counts.Bindings > 0);
            Assert.Contains(reused.Trace.OfType<ContactNavigationReuseFixture.BindingCall>(),
                call => call.Status == MovementAvailability.Known && call.Request.Static.HasValue == physicsWins);
            Assert.Equal(new[] { true, true }, reused.Results.Take(2));
            Assert.Equal(fail, reused.Failure is not null);
            ContactNavigationReuseFixture.Released();
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }

        (object[] Trace, SupportFindObservation[] Finds, bool[] Results, string? Failure,
            SupportQueryCounts Counts, SupportRouteCounts Routes) Run(bool reuse)
        {
            fixture.Trace.Clear();
            var finds = new List<SupportFindObservation>();
            SupportQueryDiagnostics.SetFindObserver(finds.Add);
            using var proof = fixture.Proof(reuse);
            var results = new List<bool>();
            string? failure = null;
            try
            {
                using var group = proof.BeginSource(ContactNavigationReuseFixture.Source());
                results.Add(proof.TryEdge(fixture.From, fixture.From));
                results.Add(proof.TryEdge(fixture.From, fixture.From));
                results.Add(proof.TryEdge(fixture.From, fixture.To));
            }
            catch (ContactNavigationReuseFixture.ProviderFailure thrown) { failure = thrown.Message; }
            return ([.. fixture.Trace], [.. finds], [.. results], failure,
                SupportQueryDiagnostics.Snapshot(), SupportQueryDiagnostics.Routes);
        }
    }

    [Fact]
    public void AdmissionAndStairPhasesRetainNoSourceSession()
    {
        var phases = new System.Collections.Concurrent.ConcurrentBag<ContactNavigationPhase>();
        using var hooks = ContactNavigationBuildHooks.Install(new()
        {
            BandCompleted = (phase, _) =>
            {
                phases.Add(phase);
                ContactNavigationReuseFixture.Released();
                if (phase == ContactNavigationPhase.Edges) return;
                Assert.Equal(0, SupportQueryDiagnostics.Snapshot().FootprintReuseHits);
                Assert.Equal(0, SupportQueryDiagnostics.Snapshot().FootprintReuseStores);
            },
        });
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            ContactNavigationBaselineTests.BuildFixture("stair-accepted-refused", new NavBakeExecution(3));
            Assert.Contains(ContactNavigationPhase.Admission, phases);
            Assert.Contains(ContactNavigationPhase.Edges, phases);
            Assert.Contains(ContactNavigationPhase.Links, phases);
            Assert.Equal(0, SupportQueryDiagnostics.Snapshot().FootprintReuseHits);
            ContactNavigationReuseFixture.Released();
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }
    }

    [Fact]
    public void ReferenceEvaluationIsCapturedAndRestoredInWorkers()
    {
        Assert.False(SupportReferenceEvaluation.Active);
        int bands = 0;
        using var hooks = ContactNavigationBuildHooks.Install(new()
        {
            BandCompleted = (_, _) =>
            {
                Assert.True(SupportReferenceEvaluation.Active);
                System.Threading.Interlocked.Increment(ref bands);
                ContactNavigationReuseFixture.Released();
            },
        });
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            byte[] ordinary = GroundNavigationBakeRoundTripTests.Write(
                ContactNavigationBaselineTests.BuildFixture("stair-accepted-refused").Bake);
            SupportQueryDiagnostics.Reset();
            using (SupportReferenceEvaluation.Begin())
            {
                byte[] reference = GroundNavigationBakeRoundTripTests.Write(
                    ContactNavigationBaselineTests.BuildFixture("stair-accepted-refused", new NavBakeExecution(3)).Bake);
                Assert.Equal(ordinary, reference);
                Assert.True(SupportReferenceEvaluation.Active);
                Assert.Equal(0, SupportQueryDiagnostics.Snapshot().FootprintReuseHits);
                Assert.Equal(0, SupportQueryDiagnostics.Snapshot().FootprintReuseStores);
                Assert.Equal(0, SupportQueryDiagnostics.Snapshot().InitialHoldReuseHits);
            }
            Assert.True(bands > 0);
            Assert.False(SupportReferenceEvaluation.Active);
            ContactNavigationReuseFixture.Released();
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }
    }

    [Fact]
    public void SourceScopeNeverNestsAnExplicitPhysicsLease()
    {
        using var fixture = new ContactNavigationReuseFixture();
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            var off = Run(false);
            SupportQueryDiagnostics.Reset();
            var on = Run(true);
            Assert.Equal(off.PhysicsLeases, on.PhysicsLeases);
            Assert.Equal(off.MovementLeases, on.MovementLeases);
            Assert.Equal(off.ProducerPins, on.ProducerPins);
            Assert.Equal(0, on.FootprintReuseHits);
            using var proof = fixture.Proof();
            using var group = proof.BeginSource(ContactNavigationReuseFixture.Source());
            using var outer = ((IPhysicsQueryLeaseSource)fixture.Scene.Physics).AcquireQueryReadLease();
            Assert.Throws<InvalidOperationException>(() => proof.TryEdge(fixture.From, fixture.To));
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }

        SupportQueryCounts Run(bool reuse)
        {
            using var proof = fixture.Proof(reuse);
            using (proof.BeginSource(ContactNavigationReuseFixture.Source()))
            {
                SupportQueryCounts before = SupportQueryDiagnostics.Snapshot();
                Assert.False(proof.TryEdge(new(float.NaN, 0, 0), fixture.To));
                Assert.Equal(before, SupportQueryDiagnostics.Snapshot());
                Assert.True(proof.TryEdge(fixture.From, fixture.To));
                Assert.True(proof.TryEdge(fixture.From, fixture.To));
            }
            ContactNavigationReuseFixture.Released();
            return SupportQueryDiagnostics.Snapshot();
        }
    }

    [Fact, Trait("Category", "NativePhysics")]
    public void SourcePublishesFootprintsWhenTheSelectedWorldHasNoReuseSession()
    {
        using var fixture = new ContactNavigationReuseFixture(physicsWins: true);
        IPhysicsWorldQueryView selected = Assert.IsAssignableFrom<IPhysicsWorldQueryView>(fixture.Context.MovementQueries);
        Assert.False(selected is IPhysicsSupportFootprintReuseSource);
        var prior = SupportQueryDiagnostics.Exchange(SupportQueryDiagnostics.ThreadState.Fresh(true));
        try
        {
            using var proof = fixture.Proof();
            using var source = proof.BeginSource(ContactNavigationReuseFixture.Source());
            Assert.True(proof.TryEdge(fixture.From, fixture.To));
            SupportQueryCounts counts = SupportQueryDiagnostics.Snapshot();
            Assert.True(counts.Volumes > 0);
            Assert.Equal(0, counts.FootprintReuseHits);
            Assert.Equal(0, counts.FootprintReuseStores);
        }
        finally { SupportQueryDiagnostics.Exchange(prior); }
    }

    [Fact]
    public void StaleSourceBasisKeepsTheOriginalAuthenticationFailure()
    {
        NavigationBuildRefusal reference = Probe(false);
        NavigationBuildRefusal reused = Probe(true);
        Assert.Equal(reference, reused);

        static NavigationBuildRefusal Probe(bool reuse)
        {
            using var fixture = new ContactNavigationReuseFixture();
            using var proof = fixture.Proof(reuse);
            var failure = Assert.Throws<NavigationBuildException>(() =>
            {
                using var group = proof.BeginSource(ContactNavigationReuseFixture.Source());
                Assert.True(proof.TryEdge(fixture.From, fixture.From));
                Assert.True(proof.TryEdge(fixture.From, fixture.From));
                fixture.Scene.Physics.AddStatic(new BoxShape(Vector3.One), Pose.At(new(10, 0, 0)));
                proof.TryEdge(fixture.From, fixture.To);
            });
            ContactNavigationReuseFixture.Released();
            Assert.Equal(NavigationBuildRefusal.MovementLeaseUnavailable, failure.Reason);
            Assert.Equal(MovementAvailability.Unresolved, failure.Availability);
            Assert.Equal(6, failure.CellX);
            Assert.Equal(4, failure.CellZ);
            return failure.Reason;
        }
    }
}
