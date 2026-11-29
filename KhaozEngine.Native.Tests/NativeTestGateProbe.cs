using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Native;

internal static class NativeTestGateProbe
{
    internal static async Task Verify(string? value)
    {
        await VerifyCases(value, preEnumerate: true);
        if (value is not null)
            await VerifyCases(value, preEnumerate: false);

        if (value == "1")
        {
            var error = Assert.Throws<NativeLibraryUnavailableException>(NativeTestGate.Require);
            Assert.Equal(NativeProbeStatus.LoadFailed, error.Reason);
            Assert.Equal(RuntimeInformation.RuntimeIdentifier, error.RuntimeIdentifier);
            Assert.Equal(KhaozNative.KHAOZ_NATIVE_ABI_VERSION, error.ExpectedAbi);
            Assert.Null(error.ActualAbi);
        }
        else if (value is not null)
        {
            var error = Assert.Throws<ArgumentOutOfRangeException>(NativeTestGate.Require);
            Assert.Equal("KE_NATIVE_TESTS", error.ParamName);
            Assert.Equal(value, error.ActualValue);
        }
    }

    private static async Task VerifyCases(string? value, bool preEnumerate)
    {
        var diagnostic = new NullMessageSink();
        var assembly = new ReflectionAssemblyInfo(typeof(NativeLoaderTests).Assembly);
        using var framework = new XunitTestFramework(diagnostic);
        using ITestFrameworkDiscoverer discoverer = framework.GetDiscoverer(assembly);
        var discovery = new Discovery();
        discoverer.Find(typeof(NativeLoaderTests).FullName, false, discovery, new DiscoveryOptions(preEnumerate));
        var cases = await discovery.Completed.Task;
        var fact = Assert.Single(cases,
            test => test.TestMethod.Method.Name == nameof(NativeLoaderTests.ChildResolvesStagedLibraryFromTestOutput));
        var theory = cases.Where(
            test => test.TestMethod.Method.Name == nameof(NativeLoaderTests.LayoutComparisonUsesNativeSizeAndOffsets)).ToArray();
        Assert.Equal(value is not null && preEnumerate ? 2 : 1, theory.Length);

        using var cancellation = new CancellationTokenSource();
        foreach (var test in theory.Prepend(fact))
        {
            Assert.True(test.Traits.TryGetValue("Category", out var categories));
            Assert.Contains("Native", categories);

            using var bus = new ResultBus();
            await test.RunAsync(diagnostic, bus, [], new ExceptionAggregator(), cancellation);
            Assert.Equal(test != fact && value is not null && !preEnumerate ? 2 : 1, bus.Results.Count);

            if (value is null)
            {
                var skip = Assert.IsAssignableFrom<ITestSkipped>(Assert.Single(bus.Results));
                Assert.Contains("KE_NATIVE_TESTS", skip.Reason, StringComparison.Ordinal);
            }
            else
            {
                Type type = value == "1" ? typeof(NativeLibraryUnavailableException) : typeof(ArgumentOutOfRangeException);
                Assert.All(bus.Results, result =>
                    Assert.Contains(type.FullName, Assert.IsAssignableFrom<ITestFailed>(result).ExceptionTypes));
            }
        }
    }

    private sealed class DiscoveryOptions(bool preEnumerate) : ITestFrameworkDiscoveryOptions
    {
        public TValue GetValue<TValue>(string name)
            => name == "xunit.discovery.PreEnumerateTheories" ? (TValue)(object)preEnumerate : default!;
        public void SetValue<TValue>(string name, TValue value) => throw new NotSupportedException();
    }

    private sealed class Discovery : LongLivedMarshalByRefObject, IMessageSink
    {
        private readonly List<IXunitTestCase> _cases = [];
        internal TaskCompletionSource<IReadOnlyList<IXunitTestCase>> Completed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool OnMessage(IMessageSinkMessage message)
        {
            if (message is ITestCaseDiscoveryMessage { TestCase: IXunitTestCase test })
                _cases.Add(test);
            if (message is IDiscoveryCompleteMessage)
                Completed.SetResult(_cases);
            return true;
        }
    }

    private sealed class ResultBus : IMessageBus
    {
        internal List<ITestResultMessage> Results { get; } = [];

        public bool QueueMessage(IMessageSinkMessage message)
        {
            if (message is ITestResultMessage result)
                Results.Add(result);
            return true;
        }

        public void Dispose() { }
    }
}
