using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Native;

public sealed class NativeTestCase : XunitTestCase
{
    [Obsolete("For xUnit deserialization.")]
    public NativeTestCase() { }

    internal NativeTestCase(IMessageSink diagnostic, ITestFrameworkDiscoveryOptions options,
        ITestMethod method, object[]? arguments = null)
        : base(diagnostic, options.MethodDisplayOrDefault(), options.MethodDisplayOptionsOrDefault(), method, arguments) { }

    public override Task<RunSummary> RunAsync(IMessageSink diagnostic, IMessageBus bus,
        object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellation)
        => base.RunAsync(diagnostic, bus, constructorArguments, NativeTestGate.Check(SkipReason, aggregator), cancellation);
}

public sealed class NativeTheoryTestCase : XunitTheoryTestCase
{
    [Obsolete("For xUnit deserialization.")]
    public NativeTheoryTestCase() { }

    internal NativeTheoryTestCase(IMessageSink diagnostic, ITestFrameworkDiscoveryOptions options, ITestMethod method)
        : base(diagnostic, options.MethodDisplayOrDefault(), options.MethodDisplayOptionsOrDefault(), method) { }

    public override Task<RunSummary> RunAsync(IMessageSink diagnostic, IMessageBus bus,
        object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellation)
        => new NativeTheoryTestCaseRunner(this, constructorArguments, diagnostic, bus,
            NativeTestGate.Check(SkipReason, aggregator), cancellation).RunAsync();
}
