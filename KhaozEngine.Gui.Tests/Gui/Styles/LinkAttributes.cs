using System;
using System.IO;
using Xunit;

namespace KhaozEngine.Tests.Gui;

/// <summary>A test that makes links. It is skipped only where the system refuses to make one, as Windows can without the right.</summary>
internal sealed class LinkFactAttribute : FactAttribute
{
    public LinkFactAttribute() => Skip = LinkRight.Refusal;
}

/// <summary>A theory whose rows make links, skipped like <see cref="LinkFactAttribute"/>.</summary>
internal sealed class LinkTheoryAttribute : TheoryAttribute
{
    public LinkTheoryAttribute() => Skip = LinkRight.Refusal;
}

internal static class LinkRight
{
    /// <summary>Why this system does not let the test make a link, or null when it does.</summary>
    internal static string? Refusal { get; } = Try();

    private static string? Try()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("khaoz-link-");
        try
        {
            File.CreateSymbolicLink(Path.Combine(folder.FullName, "link"), Path.Combine(folder.FullName, "target"));
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"This system does not let the test make a link: {error.Message}";
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
