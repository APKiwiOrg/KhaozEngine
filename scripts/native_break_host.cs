using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using Xunit;
using Xunit.Abstractions;

sealed class NativeBreakHost(string results) : IMessageSink
{
    readonly ManualResetEventSlim finished = new();
    readonly List<ITestCase> cases = new();
    readonly List<string[]> rows = new();
    bool invalid;

    static string Method(ITestCase item) => item.TestMethod.TestClass.Class.Name + "." + item.TestMethod.Method.Name;

    public bool OnMessage(IMessageSinkMessage message)
    {
        lock (rows)
        {
            if (message is ITestCaseDiscoveryMessage found)
                cases.Add(found.TestCase);
            if (message is ITestStarting)
                File.WriteAllText(results + ".started", "");
            if (message is ITestResultMessage result)
                rows.Add([Method(result.Test.TestCase), result.Test.DisplayName,
                          result is ITestPassed ? "Passed" : result is ITestFailed ? "Failed" : "Skipped"]);
            else if (message is IFailureInformation failure)
            {
                Console.Error.WriteLine(string.Join(Environment.NewLine, failure.Messages));
                invalid = true;
            }
            if (message is IDiscoveryCompleteMessage or ITestAssemblyFinished or IErrorMessage)
                finished.Set();
            return !invalid;
        }
    }

    static void Main(string[] args)
    {
        // The test dependency manifest omits the runner that the adapter copies beside it.
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory,
            "xunit.runner.utility.netcoreapp10.dll"));
        Environment.Exit(Run(args));
    }

    static int Run(string[] args)
    {
        var sink = new NativeBreakHost(args[1]);
        using var controller = new XunitFrontController(AppDomainSupport.Denied, args[0], shadowCopy: false);
        var discovery = TestFrameworkOptions.ForDiscovery();
        discovery.SetPreEnumerateTheories(true);
        controller.Find(false, sink, discovery);
        sink.finished.Wait();
        var entry = args[2];
        var selected = sink.cases.Where(item => entry.StartsWith('~')
            ? item.DisplayName.Contains(entry[1..]) : Method(item) == entry).ToArray();
        if (sink.invalid || selected.Length == 0)
            return 2;

        sink.finished.Reset();
        var execution = TestFrameworkOptions.ForExecution();
        execution.SetDisableParallelization(true);
        controller.RunTests(selected, sink, execution);
        sink.finished.Wait();
        if (sink.invalid)
            return 2;
        File.WriteAllText(args[1], JsonSerializer.Serialize(sink.rows));
        return sink.rows.Any(row => row[2] == "Failed") ? 1 : 0;
    }
}
