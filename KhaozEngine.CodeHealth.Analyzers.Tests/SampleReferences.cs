using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace KhaozEngine.Tests.CodeHealth;

/// <summary>The platform assemblies without xunit, read once, and the same set with the two xunit assemblies last.</summary>
internal static class SampleReferences
{
    private static readonly ImmutableArray<MetadataReference> Platform = Read(
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(path => path.Length > 0 &&
            !Path.GetFileNameWithoutExtension(path).StartsWith("xunit", StringComparison.OrdinalIgnoreCase)));

    private static readonly ImmutableArray<MetadataReference> PlatformAndXunit = Platform.AddRange(Read(
        [typeof(Xunit.Assert).Assembly.Location, typeof(Xunit.FactAttribute).Assembly.Location]));

    public static ImmutableArray<MetadataReference> For(bool withXunit) => withXunit ? PlatformAndXunit : Platform;

    private static ImmutableArray<MetadataReference> Read(IEnumerable<string> paths) =>
        [.. paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(path => MetadataReference.CreateFromFile(path))];
}
