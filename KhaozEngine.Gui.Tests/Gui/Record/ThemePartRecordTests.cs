using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;

namespace KhaozEngine.Tests.Gui;

/// <summary>Records the parts of a theme that no row shows: files, pages, names, fonts and their end.</summary>
public sealed class ThemePartRecordTests : RecordTest
{
    private static readonly RecordLines Lines = new("theme-part-record-v1", "theme-part-dictionary-v1");

    private static readonly (string Name, Action<StringBuilder> Write)[] Cases = [.. ThemePageCases.All, .. ThemeFileCases.All, .. ThemeAssetCases.All, .. ThemeMotionCases.All, .. ThemeEditCases.All, .. ThemeWindowCases.All, .. ThemeNumberCases.All, .. ThemeLimitCases.All, .. ThemeWordCases.All, .. SharedDrawingCases.All, .. SharedLimitCases.All, .. SharedSeldomCases.All];

    [Fact]
    public void Theme_parts_match_the_record()
    {
        string first = "theme-part-record-v1\n" + string.Concat(Cases.Select(Record));
        string second = "theme-part-record-v1\n" + string.Concat(Cases.Reverse().Select(Record).Reverse());
        string? reordered = RecordGolden.Difference("ThemeParts reordered", first, second);
        Assert.True(reordered is null, reordered);
        string? difference = RecordGolden.Check("ThemeParts", Lines.Pack(first), Lines.Expand, dense: true);
        Assert.True(difference is null, difference);
    }

    private static string Record((string Name, Action<StringBuilder> Write) entry)
    {
        var output = new StringBuilder("case=").Append(entry.Name).Append('\n');
        entry.Write(output);
        return output.ToString();
    }
}
