using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Native;

internal sealed class NativeTheoryTestCaseRunner(
    IXunitTestCase testCase, object[] constructorArguments, IMessageSink diagnostic, IMessageBus bus,
    ExceptionAggregator aggregator, CancellationTokenSource cancellation)
    : XunitTheoryTestCaseRunner(testCase, testCase.DisplayName, testCase.SkipReason, constructorArguments,
        diagnostic, bus, aggregator, cancellation)
{
    protected override Task AfterTestCaseStartingAsync()
        => Aggregator.HasExceptions || !string.IsNullOrEmpty(SkipReason)
            ? Task.CompletedTask
            : base.AfterTestCaseStartingAsync();

    protected override async Task<RunSummary> RunTestAsync()
    {
        var summary = await base.RunTestAsync();
        if (summary.Total > 0 || CancellationTokenSource.IsCancellationRequested)
            return summary;

        // xUnit clears the case aggregator after running the rows, including when no rows reported a result.
        if (!Aggregator.HasExceptions && string.IsNullOrEmpty(SkipReason))
            Aggregator.Add(new InvalidOperationException($"No data found for {DisplayName}."));

        var runner = CreateTestRunner(CreateTest(TestCase, DisplayName), MessageBus, TestClass, ConstructorArguments,
            TestMethod, TestMethodArguments, SkipReason, [], Aggregator, CancellationTokenSource);
        summary.Aggregate(await runner.RunAsync());
        return summary;
    }
}
