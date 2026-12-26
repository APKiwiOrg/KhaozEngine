using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>Every script, by group. The same source runs against the frozen engine and against the one under test, so it uses
/// only what both have in public, and never says what kind of list holds objects, markers or tags.</summary>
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

    /// <summary>Runs one group in a scratch folder. <paramref name="format1"/> is the folder of the committed format 1 files.</summary>
    public static void Run(string group, SaveReceipt receipt, string scratch, string format1)
    {
        var cases = new SaveCases(receipt);
        All[group](cases, format1);
        cases.Run(scratch);
    }
}
