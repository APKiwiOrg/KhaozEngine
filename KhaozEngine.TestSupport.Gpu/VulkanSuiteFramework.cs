using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Tests.Native;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Gpu;

public sealed class VulkanSuiteFramework(IMessageSink diagnostic) : XunitTestFramework(diagnostic)
{
    static bool MetalEvidence => !string.IsNullOrEmpty(MetalSuiteObservation.EvidenceDirectory);
    static bool VulkanEvidence => !string.IsNullOrEmpty(VulkanSuiteObservation.EvidenceDirectory);

    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName)
        => !MetalEvidence && !VulkanEvidence
            ? base.CreateExecutor(assemblyName)
            : new EvidenceExecutor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    internal static IEnumerable<IXunitTestCase> Capture(string assembly, IEnumerable<IXunitTestCase> cases)
    {
        bool metal = MetalEvidence && MetalSuiteObservation.Observes(assembly);
        if (!metal && !VulkanEvidence) return cases;
        if (VulkanEvidence) VulkanSuiteObservation.ObserveExecution(assembly);
        if (metal) MetalSuiteObservation.ObserveExecution(assembly);
        return cases.Select(test => new EvidenceCase(test));
    }

    sealed class EvidenceExecutor(AssemblyName assembly, ISourceInformationProvider source, IMessageSink diagnostic)
        : XunitTestFrameworkExecutor(assembly, source, diagnostic)
    {
        readonly string _assemblyName = assembly.Name!;

        protected override async void RunTestCases(IEnumerable<IXunitTestCase> testCases, IMessageSink sink,
            ITestFrameworkExecutionOptions options)
        {
            using var runner = new EvidenceAssemblyRunner(TestAssembly, Capture(_assemblyName, testCases),
                DiagnosticMessageSink, sink, options);
            await runner.RunAsync();
        }
    }

    internal class EvidenceAssemblyRunner(ITestAssembly assembly, IEnumerable<IXunitTestCase> cases,
        IMessageSink diagnostic, IMessageSink execution, ITestFrameworkExecutionOptions options)
        : XunitTestAssemblyRunner(assembly, cases, diagnostic, execution, options)
    {
        protected override async Task BeforeTestAssemblyFinishedAsync()
        {
            await base.BeforeTestAssemblyFinishedAsync();
            VulkanSuiteObservation.CompleteExecution();
            MetalSuiteObservation.CompleteExecution();
        }
    }

    sealed class EvidenceCase : Xunit.LongLivedMarshalByRefObject, IXunitTestCase
    {
        IXunitTestCase test = null!;

        public EvidenceCase() { }
        internal EvidenceCase(IXunitTestCase test) => this.test = test;

        public Exception InitializationException => test.InitializationException;
        public IMethodInfo Method => test.Method;
        public int Timeout => test.Timeout;
        public string DisplayName => test.DisplayName;
        public string SkipReason => test.SkipReason;
        public ISourceInformation SourceInformation { get => test.SourceInformation; set => test.SourceInformation = value; }
        public ITestMethod TestMethod => test.TestMethod;
        public object[] TestMethodArguments => test.TestMethodArguments;
        public Dictionary<string, List<string>> Traits => test.Traits;
        public string UniqueID => test.UniqueID;
        public void Deserialize(IXunitSerializationInfo info) => test = info.GetValue<IXunitTestCase>("case");
        public void Serialize(IXunitSerializationInfo info) => info.AddValue("case", test);

        public Task<RunSummary> RunAsync(IMessageSink diagnostic, IMessageBus bus, object[] arguments,
            ExceptionAggregator exceptions, CancellationTokenSource cancel)
        {
            if (test is NativeTestCase or NativeTheoryTestCase)
                exceptions = NativeTestGate.Check(test.SkipReason, exceptions);

            if (test is XunitTheoryTestCase)
                return new EvidenceTheoryRunner(test, arguments, diagnostic, bus, exceptions, cancel).RunAsync();

            if (test is NativeTestCase || test.GetType() == typeof(XunitTestCase))
                return new EvidenceCaseRunner(test, arguments, bus, exceptions, cancel).RunAsync();

            return test.RunAsync(diagnostic, bus, arguments, exceptions, cancel);
        }
    }

    sealed class EvidenceCaseRunner(IXunitTestCase test, object[] arguments, IMessageBus bus,
        ExceptionAggregator exceptions, CancellationTokenSource cancel)
        : XunitTestCaseRunner(test, test.DisplayName, test.SkipReason, arguments, test.TestMethodArguments, bus, exceptions, cancel)
    {
        protected override XunitTestRunner CreateTestRunner(ITest test, IMessageBus bus, Type type, object[] constructorArgs,
            MethodInfo method, object[] methodArgs, string skip, IReadOnlyList<BeforeAfterTestAttribute> attributes,
            ExceptionAggregator exceptions, CancellationTokenSource cancel)
            => new EvidenceTestRunner(test, bus, type, constructorArgs, method, methodArgs, skip, attributes, exceptions, cancel);
    }

    sealed class EvidenceTheoryRunner(IXunitTestCase test, object[] arguments, IMessageSink diagnostic,
        IMessageBus bus, ExceptionAggregator exceptions, CancellationTokenSource cancel)
        : XunitTheoryTestCaseRunner(test, test.DisplayName, test.SkipReason, arguments, diagnostic, bus, exceptions, cancel)
    {
        protected override Task AfterTestCaseStartingAsync()
            => TestCase is NativeTheoryTestCase && (Aggregator.HasExceptions || !string.IsNullOrEmpty(SkipReason))
                ? Task.CompletedTask : base.AfterTestCaseStartingAsync();

        protected override XunitTestRunner CreateTestRunner(ITest test, IMessageBus bus, Type type, object[] constructorArgs,
            MethodInfo method, object[] methodArgs, string skip, IReadOnlyList<BeforeAfterTestAttribute> attributes,
            ExceptionAggregator exceptions, CancellationTokenSource cancel)
            => new EvidenceTestRunner(test, bus, type, constructorArgs, method, methodArgs, skip, attributes, exceptions, cancel);
    }

    sealed class EvidenceTestRunner(ITest test, IMessageBus bus, Type type, object[] constructorArgs,
        MethodInfo method, object[] methodArgs, string skip, IReadOnlyList<BeforeAfterTestAttribute> attributes,
        ExceptionAggregator exceptions, CancellationTokenSource cancel)
        : XunitTestRunner(test, bus, type, constructorArgs, method, methodArgs, skip, attributes, exceptions, cancel)
    {
        protected override async Task<Tuple<decimal, string>> InvokeTestAsync(ExceptionAggregator aggregator)
        {
            string? previous = VulkanTestAudit.TestMethod;
            VulkanTestAudit.TestMethod = $"{TestClass.FullName}.{TestMethod.Name}";
            using var metal = MetalEvidence ? new MetalSuiteObservation.Case() : null;
            try
            {
                var result = await base.InvokeTestAsync(aggregator);
                string? receipt = VulkanSuiteRefusals.Describe(aggregator.ToException());
                string prefix = MetalEvidence ? "KE_METAL" : "KE_VULKAN";
                string output = result.Item2 + $"\n{prefix}_TEST_HOST {Environment.ProcessId}\n";
                if (receipt is not null) output += $"{prefix}_FAILURE {receipt}\n";
                if (metal is not null) output += $"KE_METAL_CASE_EVIDENCE {metal.Encode()}\n";
                return Tuple.Create(result.Item1, output);
            }
            finally
            {
                VulkanTestAudit.TestMethod = previous;
            }
        }
    }
}
