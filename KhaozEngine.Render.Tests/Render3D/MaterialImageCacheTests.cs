using System;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

/// <summary>Concurrent misses on one material image identity decode it once (issue #1776). A miss registers its
/// identity as in flight before it decodes, so a second load of the same image joins that decode and shares its
/// source, and a failed decode reaches the load that joined it without being remembered, so the next load decodes
/// again. The gates hold the first decode open until the second caller has joined it, so no step depends on timing,
/// and a cache that let the second caller decode on its own fails the join check instead of hanging.</summary>
public sealed class MaterialImageCacheTests
{
    const string Identity = "sha256:material-image-cache-tests";

    [Fact]
    public async Task Concurrent_misses_on_one_identity_decode_once_and_share_the_source()
    {
        using var decode = new GatedDecode(failFirst: false);
        var cache = new MaterialImageCache(decode.Decode, _ => decode.Joined.Set());

        (Task<MaterialImageSource?> first, Task<MaterialImageSource?> second) = await decode.TwoMisses(cache);

        Assert.NotNull(await first);
        Assert.Same(await first, await second);
        Assert.Equal(1, decode.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_failed_decode_reaches_its_waiter_and_the_next_miss_decodes_again(bool backendUnavailable,
        bool ownerFilterReenters)
    {
        var failure = new NativeImageBackendFailure(NativeImageBackendStatus.AbiMismatch, "test-rid", 5, 4);
        using var decode = new GatedDecode(failFirst: true, backendUnavailable
            ? new ImageDecodeException(ImageDecodeStatus.BackendUnavailable, "stale", failure) : null, ownerFilterReenters);
        var cache = new MaterialImageCache(decode.Decode, decode.OnJoined);

        (Task<MaterialImageSource?> first, Task<MaterialImageSource?> second) = await decode.TwoMisses(cache);

        foreach (Task<MaterialImageSource?> miss in new[] { first, second })
        {
            if (!backendUnavailable)
            {
                Assert.Null(await miss);
                continue;
            }

            var refusal = await Assert.ThrowsAsync<ImageDecodeException>(() => miss);
            Assert.Equal(ImageDecodeStatus.BackendUnavailable, refusal.Status);
            Assert.Equal(failure, refusal.BackendFailure);
        }

        Assert.False(decode.FilterJoinedThePendingDecode);
        Assert.Equal(ownerFilterReenters ? 2 : 1, decode.Calls);

        MaterialImageSource? retried = cache.Resolve(Identity, decode.Png);
        Assert.NotNull(retried);
        Assert.Equal(2, decode.Calls);
        if (ownerFilterReenters) Assert.Same(decode.FilterSource, retried);
        // The source that did decode is kept while it is referenced, so a later load decodes nothing.
        Assert.Same(retried, cache.Resolve(Identity, decode.Png));
        Assert.Equal(2, decode.Calls);
    }

    [Fact]
    public void A_joined_waiters_filter_can_wait_for_a_sibling_waiter_to_receive_the_failure()
    {
        var failure = new NativeImageBackendFailure(NativeImageBackendStatus.AbiMismatch, "test-rid", 5, 4);
        var thrown = new ImageDecodeException(ImageDecodeStatus.BackendUnavailable, "stale", failure);
        byte[] png = MaterialGlbFixture.UniquePng();
        using var ownerEntered = new ManualResetEventSlim();
        using var releaseOwner = new ManualResetEventSlim();
        using var firstJoined = new ManualResetEventSlim();
        using var secondJoined = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        Thread? second = null;
        Exception? ownerOutcome = null, firstOutcome = null, secondOutcome = null;

        var cache = new MaterialImageCache((_, _) =>
        {
            ownerEntered.Set();
            releaseOwner.Wait();
            throw thrown;
        }, _ =>
        {
            if (Thread.CurrentThread != second)
            {
                firstJoined.Set();
                return;
            }

            secondJoined.Set();
            releaseSecond.Wait();
            // A pending interrupt fires only on a blocking monitor entry, so a cache that still holds the entry
            // monitor during the first waiter's filter ends this waiter with ThreadInterruptedException, not a hang.
            Thread.CurrentThread.Interrupt();
        });

        bool SecondFinishes()
        {
            releaseSecond.Set();
            second!.Join();
            return true;
        }

        var owner = new Thread(() =>
        {
            try { cache.Resolve(Identity, png); }
            catch (Exception ex) { ownerOutcome = ex; }
        });
        var first = new Thread(() =>
        {
            try { cache.Resolve(Identity, png); }
            catch (ImageDecodeException ex) when (SecondFinishes()) { firstOutcome = ex; }
            catch (Exception ex) { firstOutcome = ex; }
        });
        second = new Thread(() =>
        {
            try { cache.Resolve(Identity, png); }
            catch (Exception ex) { secondOutcome = ex; }
        });

        owner.Start();
        ownerEntered.Wait();
        first.Start();
        firstJoined.Wait();
        second.Start();
        secondJoined.Wait();
        releaseOwner.Set();
        owner.Join();
        first.Join();
        second.Join();

        foreach (Exception? outcome in new[] { ownerOutcome, firstOutcome, secondOutcome })
        {
            var refusal = Assert.IsType<ImageDecodeException>(outcome);
            Assert.Equal(ImageDecodeStatus.BackendUnavailable, refusal.Status);
            Assert.Equal(failure, refusal.BackendFailure);
        }
    }

    /// <summary>A decode seam whose first call parks until released, then fails or throws on request.</summary>
    sealed class GatedDecode(bool failFirst, Exception? thrown = null, bool ownerFilterReenters = false) : IDisposable
    {
        [ThreadStatic] static bool _inFilter;
        readonly ManualResetEventSlim _entered = new();
        readonly ManualResetEventSlim _release = new();
        int _calls;

        internal ManualResetEventSlim Joined { get; } = new();
        internal bool FilterJoinedThePendingDecode { get; private set; }
        internal MaterialImageSource? FilterSource { get; private set; }
        internal byte[] Png { get; } = MaterialGlbFixture.UniquePng();
        internal int Calls => Volatile.Read(ref _calls);

        internal MaterialImageSource? Decode(string identity, ReadOnlySpan<byte> encoded)
        {
            if (Interlocked.Increment(ref _calls) > 1) return MaterialImageSource.TryCreate(identity, encoded);
            _entered.Set();
            _release.Wait();
            if (thrown is not null) throw thrown;
            return failFirst ? null : MaterialImageSource.TryCreate(identity, encoded);
        }

        internal void OnJoined(string identity)
        {
            if (_inFilter) throw new JoinedFromFilter();
            Joined.Set();
        }

        MaterialImageSource? OwnerMiss(MaterialImageCache cache)
        {
            try { return cache.Resolve(Identity, Png); }
            catch (ImageDecodeException) when (ownerFilterReenters && Reenter(cache)) { throw; }
        }

        // An exception escaping a filter is swallowed by the runtime, so the join is reported through a flag.
        bool Reenter(MaterialImageCache cache)
        {
            _inFilter = true;
            try { FilterSource = cache.Resolve(Identity, Png); }
            catch (JoinedFromFilter) { FilterJoinedThePendingDecode = true; }
            finally { _inFilter = false; }
            return false;
        }

        sealed class JoinedFromFilter : Exception;

        /// <summary>Two finished loads of one identity, the first released only once the second joined its decode.</summary>
        internal async Task<(Task<MaterialImageSource?> First, Task<MaterialImageSource?> Second)> TwoMisses(MaterialImageCache cache)
        {
            Task<MaterialImageSource?> first = Task.Run(() => OwnerMiss(cache));
            Task<MaterialImageSource?>? second = null;
            try
            {
                WaitHandle.WaitAny([_entered.WaitHandle, ((IAsyncResult)first).AsyncWaitHandle]);
                Assert.True(_entered.IsSet, "the first miss never reached its decode");
                second = Task.Run(() => cache.Resolve(Identity, Png));
                WaitHandle.WaitAny([Joined.WaitHandle, ((IAsyncResult)second).AsyncWaitHandle]);
                Assert.True(Joined.IsSet, "the second miss decoded on its own instead of joining the decode in flight");
            }
            finally
            {
                _release.Set();
            }
            await ((Task)Task.WhenAll(first, second!)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return (first, second!);
        }

        public void Dispose()
        {
            _release.Set();
            _entered.Dispose();
            _release.Dispose();
            Joined.Dispose();
        }
    }
}
