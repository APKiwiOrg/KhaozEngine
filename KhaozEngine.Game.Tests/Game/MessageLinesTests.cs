using KhaozEngine.Game;
using Xunit;

namespace KhaozEngine.Tests.Game;

public sealed class MessageLinesTests
{
    public static TheoryData<string, string> Texts => new()
    {
        { $"{A(40)} {A(39)} {A(1)}", $"{A(40)} {A(39)}\n{A(1)}" },
        { $"{A(40)} {A(40)} {A(39)}", $"{A(40)}\n{A(40)} {A(39)}" },
        { $"{A(100)} {A(5)} {A(100)}", $"{A(100)}\n{A(5)}\n{A(100)}" },
        { $"{A(5)}\n\n{A(5)} ", $"{A(5)}\n\n{A(5)}" },
        { Of('\u4e2d', 41), $"{Of('\u4e2d', 40)}\n\u4e2d" },
        { Of('\u30ab', 40) + "\u3002", $"{Of('\u30ab', 39)}\n\u30ab\u3002" },
        { Of('\u4e2d', 39) + "\u300c\u4e2d", $"{Of('\u4e2d', 39)}\n\u300c\u4e2d" },
        { $"{Of('\u4e2d', 38)}Vulkan", $"{Of('\u4e2d', 38)}\nVulkan" },
        { $"{Of('\uac00', 30)} {Of('\uac00', 30)}", $"{Of('\uac00', 30)}\n{Of('\uac00', 30)}" },
        { $"{Of('o', 77)}e\u0301 {A(1)}", $"{Of('o', 77)}e\u0301 {A(1)}" },
    };

    /// <summary>Latin, a full line, a word that is too long, given breaks, then Chinese, Japanese, mixed, Korean and a combined character.</summary>
    [Theory]
    [MemberData(nameof(Texts))]
    public void A_text_breaks_where_its_script_allows_it(string text, string expected)
        => Assert.Equal(expected, MessageLines.Wrap(text));

    static string A(int length) => Of('a', length);
    static string Of(char character, int length) => new(character, length);
}
