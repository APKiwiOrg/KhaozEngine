using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.TileWorld.Saves;

// The frozen engine compiles this source too, so it uses only what both have in public and never names the lists of a region.
/// <summary>Every script, by group.</summary>
internal static partial class SaveScripts
{
    static readonly Dictionary<string, Action<SaveCases, string>> All = new(StringComparer.Ordinal)
    {
        ["base"] = Base,
        ["edits"] = Edits,
        ["saving"] = Saving,
        ["order"] = Order,
        ["rare"] = Rare,
        ["editing"] = Editing,
        ["walks"] = Walks,
        ["prefabs"] = Prefabs,
        ["refused"] = Refused,
        ["stopped"] = Stopped,
    };

    public static IReadOnlyCollection<string> Groups => All.Keys;

    /// <summary>Runs one group in a scratch folder, with the folder of the committed format 1 files.</summary>
    public static void Run(string group, SaveReceipt receipt, string scratch, string format1)
    {
        var cases = new SaveCases(receipt);
        All[group](cases, format1);
        cases.Run(scratch);
    }
}
