using System;
using System.IO;

namespace KhaozEngine.Tests.Gpu;

internal sealed class WaterOpticsCaptureDirectory : IDisposable
{
    DirectoryInfo? _owned;

    internal WaterOpticsCaptureDirectory(string prefix)
        : this(prefix, Environment.GetEnvironmentVariable("KE_WATER_OPTICS_OUTPUT")) { }

    internal WaterOpticsCaptureDirectory(string prefix, string? configured)
    {
        if (!string.IsNullOrEmpty(configured))
        {
            Root = Path.GetFullPath(configured);
            return;
        }

        _owned = Directory.CreateTempSubdirectory(prefix);
        Root = _owned.FullName;
    }

    internal string Root { get; }

    public void Dispose()
    {
        var owned = _owned;
        _owned = null;
        if (owned is not null && Directory.Exists(owned.FullName))
            owned.Delete(recursive: true);
    }
}
