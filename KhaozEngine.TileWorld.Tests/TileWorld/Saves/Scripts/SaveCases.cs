using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>The cases of a group. Each has folders of its own, so eight run at a time: a save waits for the disk and hardly computes.</summary>
internal sealed class SaveCases(SaveReceipt receipt)
{
    readonly List<(string Key, Action<SaveCase> Script)> _cases = [];

    public void Add(string key, Action<SaveCase> script) => _cases.Add((key, script));

    public void CannotAnswer(string key) => receipt.CannotAnswer(key);

    public void Run(string scratch) => Parallel.ForEach(_cases, new ParallelOptions { MaxDegreeOfParallelism = 8 },
        one => SaveCase.Run(receipt, scratch, one.Key, one.Script));
}
