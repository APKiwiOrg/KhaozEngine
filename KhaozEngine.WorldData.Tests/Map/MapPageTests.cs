using System;
using System.IO;
using Xunit;
using static KhaozEngine.Tests.WorldData.MapReading.MapPageTrace;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapPageTests
{
    [Fact]
    public void DirectoryAndIndexPageAnswersMatchNativeFixtures() =>
        Match("pages.tsv", MapPageRecipeTrace.Groups());

    [Fact]
    public void LookupOrderAndSparseKnowledgeMatchNativeFixtures() =>
        Match("page-questions.tsv", MapPageQuestionTrace.Groups());

    static void Match(string name, string rows)
    {
        string? output = Environment.GetEnvironmentVariable("KE_MAP_PAGES_OUTPUT");
        if (!string.IsNullOrEmpty(output))
        {
            File.WriteAllText(Path.Combine(output, name), rows);
            return;
        }
        Assert.Equal(File.ReadAllText(Fixture(name)).ReplaceLineEndings("\n"), rows);
    }
}
