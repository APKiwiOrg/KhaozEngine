using System.Collections.Generic;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace KhaozEngine.Tests.Native;

public sealed class NativeFactDiscoverer(IMessageSink diagnostic) : FactDiscoverer(diagnostic)
{
    protected override IXunitTestCase CreateTestCase(
        ITestFrameworkDiscoveryOptions options, ITestMethod method, IAttributeInfo fact)
        => new NativeTestCase(DiagnosticMessageSink, options, method);
}

public sealed class NativeTheoryDiscoverer(IMessageSink diagnostic) : TheoryDiscoverer(diagnostic)
{
    protected override IEnumerable<IXunitTestCase> CreateTestCasesForDataRow(
        ITestFrameworkDiscoveryOptions options, ITestMethod method, IAttributeInfo theory, object[] data)
        => [new NativeTestCase(DiagnosticMessageSink, options, method, data)];

    protected override IEnumerable<IXunitTestCase> CreateTestCasesForTheory(
        ITestFrameworkDiscoveryOptions options, ITestMethod method, IAttributeInfo theory)
        => [new NativeTheoryTestCase(DiagnosticMessageSink, options, method)];
}
