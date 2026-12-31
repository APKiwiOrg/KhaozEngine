using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace KhaozEngine.Tests;

public sealed class TestOwnedThreadsTests
{
    [Fact]
    public async Task Async_actor_flows_context_across_owned_continuations_without_changing_its_parent()
    {
        var value = new AsyncLocal<string?> { Value = "parent" };
        using var entered = new ControlledHold("The async actor did not enter.", TimeSpan.FromSeconds(10));
        var resume = new TaskCompletionSource();
        Task actor = DedicatedThread.Run(async () =>
        {
            Assert.False(Thread.CurrentThread.IsThreadPoolThread);
            Assert.Equal("parent", value.Value);
            value.Value = "child";
            entered.Release();
            await resume.Task;
            Assert.False(Thread.CurrentThread.IsThreadPoolThread);
            Assert.Equal("child", value.Value);
            await Task.Yield();
            Assert.False(Thread.CurrentThread.IsThreadPoolThread);
            Assert.Equal("child", value.Value);
        });
        Task producer = DedicatedThread.Run(() =>
        {
            entered.Hold();
            resume.SetResult();
        });

        Assert.Equal("parent", value.Value);
        await Task.WhenAll(actor, producer).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("parent", value.Value);
    }

    [Fact]
    public async Task Async_actor_reports_an_exception_after_yielding()
    {
        var expected = new InvalidOperationException("async actor failure");
        Task actor = DedicatedThread.Run(async () =>
        {
            await Task.Yield();
            throw expected;
        });

        Exception actual = await Assert.ThrowsAsync<InvalidOperationException>(
            () => actor.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Same(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ended_actor_hands_its_value_on_without_a_pool_thread(bool asynchronous)
    {
        using var attached = new ControlledHold("The continuation was never attached.", TimeSpan.FromSeconds(10));
        Task<int> actor = asynchronous
            ? DedicatedThread.Run(async () =>
            {
                attached.Hold();
                await Task.Yield();
                return 42;
            })
            : DedicatedThread.Run(() =>
            {
                attached.Hold();
                return 42;
            });
        Task<(int, bool)> observed = actor.ContinueWith(ended => (ended.Result, Thread.CurrentThread.IsThreadPoolThread),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        attached.Release();

        Assert.Equal((42, false), await observed);
    }
}
