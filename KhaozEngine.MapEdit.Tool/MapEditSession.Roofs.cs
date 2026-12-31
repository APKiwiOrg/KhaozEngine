using System.Linq;
using KhaozEngine.MapDoc.Render3D;

namespace KhaozEngine.MapEdit;

public sealed partial class MapEditSession
{
    ValidateResult WithRoofsLocked(ValidateResult result)
    {
        var report = MapRoofReport.Of(_doc!, _storagePath ?? _path!, NativeRenderHost);
        return result with
        {
            Valid = result.Valid && report.Findings.Count == 0,
            RoofErrors = report.Findings.Select(f => f.Message).ToArray(),
            RoofsUnchecked = report.Unchecked,
        };
    }

    /// <summary>A written map stays written. The render policy belongs to the game and can change without the map.</summary>
    SaveResult WithRoofWarningsLocked(SaveResult result)
    {
        var report = MapRoofReport.Of(_doc!, _storagePath ?? _path!, NativeRenderHost);
        return result with { Warnings = report.Findings.Select(f => f.Message).Concat(report.Unchecked is { } missed ? [missed] : []).ToArray() };
    }
}
