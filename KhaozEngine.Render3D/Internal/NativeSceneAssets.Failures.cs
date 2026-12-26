using System.Collections.Generic;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeSceneAssets
{
    readonly List<string> _unreported = [];

    /// <summary>Logs what failed while a view was captured. A clock or a synchronous sink of the host can change the scene, so this waits for the packet.</summary>
    internal void ReportFailures()
    {
        while (_unreported.Count > 0)
        {
            string failure = _unreported[0];
            _unreported.RemoveAt(0);
            Report(failure);
        }
    }

    static void Report(string failure)
    {
        try
        {
            Log.For<NativeSceneAssets>().Error(failure);
        }
        catch
        {
            // A caller-supplied clock can throw while reporting.
        }
    }
}
