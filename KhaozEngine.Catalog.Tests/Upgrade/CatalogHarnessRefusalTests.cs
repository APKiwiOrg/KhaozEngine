using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;
using KhaozEngine.Tests.Catalog.Publish;
using KhaozEngine.Tests.Catalog.Sqlite;
using Xunit;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>Readiness keeps its producer's outcome.</summary>
public sealed class CatalogHarnessRefusalTests
{
    [Fact]
    public void ReportLinesAreAnOwnedReadOnlySnapshot()
    {
        string[] source = ["first diagnostic", "second diagnostic"];
        var failure = new CatalogScriptException(CatalogScriptRefusal.RunnerCompletedBeforePhase, "refused")
        { ReportLines = source };
        source[0] = "changed";

        Assert.Equal(new[] { "first diagnostic", "second diagnostic" }, failure.ReportLines);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)failure.ReportLines!)[0] = "changed");
        Assert.Throws<NotSupportedException>(() => ((ICollection)failure.ReportLines!).SyncRoot);
    }

    [Fact]
    public async Task ACompletedRunnerCannotStandInForAMissingReadinessSignal()
    {
        var owner = new CatalogRunnerLifetime();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ContentUpgradeReport> producer = owner.Start(_ => Task.FromResult(new ContentUpgradeReport(
            ContentUpgradeOutcome.UpToDate, 1, 1, [], [])));
        try
        {
            var failure = await Assert.ThrowsAsync<CatalogScriptException>(
                () => owner.ReadyAsync(ready.Task, producer, CatalogPhase.FirstCommit));

            Assert.IsAssignableFrom<InvalidOperationException>(failure);
            Assert.Equal(CatalogScriptRefusal.RunnerCompletedBeforePhase, failure.Reason);
            Assert.Equal(CatalogPhase.FirstCommit, failure.Phase);
            Assert.False(owner.Diagnostic.Task.IsCompleted);

            ready.TrySetResult();
            await owner.ReadyAsync(ready.Task, producer, CatalogPhase.FirstCommit);
        }
        finally
        {
            await owner.FinishAsync();
        }
    }
}
